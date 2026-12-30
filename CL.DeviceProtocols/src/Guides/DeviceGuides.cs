using System.Collections;
using CL.DeviceProtocols.Guides;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

/// <summary>
/// The guides of a device. A device class has a class derived from this one when it knows better how to lead people through something, and
/// adds that in its constructor. "setup" and every function have a guide by themselves.
/// </summary>
public class DeviceGuides : DeviceSection, IReadOnlyCollection<Guide>
{
    private readonly Dictionary<string, Guide> _own = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public int Count => All().Count();

    /// <summary>A guide by name, in any case; null when there is none.</summary>
    public Guide? Find(string name) => All().FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Starts a guide by name, e.g. "setup". When it runs for this device already, that one is returned.</summary>
    /// <param name="name">The name, in any case.</param>
    /// <param name="given">Values that need not be asked for, or null.</param>
    public Result<GuideRun> Start(string name, DeviceArguments? given = null) => Find(name) is { } guide
        ? Device.Network.GuideRuns.Start(guide, Device.Key, given)
        : Error.NotFound(DeviceProtocolsErrors.GuideNotFound, $"{Device.Name} has no guide \"{name}\".");

    /// <inheritdoc/>
    public IEnumerator<Guide> GetEnumerator() => All().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Adds a guide. One with the name of a function takes the place of its automatic guide.</summary>
    /// <param name="name">The name in code.</param>
    /// <param name="label">The name for people.</param>
    /// <param name="run">The steps.</param>
    /// <exception cref="ArgumentException">There is a guide with this name.</exception>
    protected void Add(string name, GuideText label, Func<GuideContext, Task> run)
    {
        if (!_own.TryAdd(name, new Guide(name, label, run))) throw new ArgumentException($"The guide {name} is defined twice.");
    }

    private IEnumerable<Guide> All()
    {
        if (!IsAttached) return _own.Values;
        return _own.Values.Append(new Guide("setup", ("setup", "Set up"), g => StandardGuides.SetUpAsync(Device, g))).Concat(StandardGuides.Of(Device)).DistinctBy(g => g.Name, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>The guides that follow from what a device can do.</summary>
internal static class StandardGuides
{
    public static IEnumerable<Guide> Of(Device device)
    {
        foreach (var codes in device.All<ICodeSlots>().Where(c => c.CanLearn).Take(1))
            yield return new Guide("learn", ("learn", "Add a tag or code"), g => LearnAsync(device, codes, g));
        yield return new Guide("read", ("read", "Read it again"), g => ReadAsync(device, g)) { Description = ("read.about", "Asks the device which product it is, what it can do and how it is set.") };
        yield return new Guide("check", ("check", "Find out what is wrong"), g => CheckAsync(device, g));
        foreach (var f in device.Functions) yield return new Guide(f.Name, f.Label, g => RunAsync(device, f, g)) { Description = f.Description is { } about ? new GuideText("", about) : null };
    }

    /// <summary>The setup of the device. One that was never read is read first: before that it is not known what there is to set up.</summary>
    public static async Task SetUpAsync(Device device, GuideContext g)
    {
        var now = device.IsReady ? device : await ReadNowAsync(device, g).ConfigureAwait(false);
        await now.Setup.RunAsync(g).ConfigureAwait(false);
    }

    private static async Task ReadAsync(Device device, GuideContext g)
    {
        await g.ShowAsync(new GuideText("read.start", "I ask {device} what it is, what it can do and how it is set.", ("device", device.Name)),
            ("read.stays", "Its name, its room and its settings stay as they are.")).ConfigureAwait(false);
        var now = await ReadNowAsync(device, g).ConfigureAwait(false);
        var settings = now.Settings.Count(s => !s.IsHidden);
        g.Done(now is UnknownDevice
            ? new GuideText("read.done.unknown", "I read it. No catalogue knows this product, but it works with everything it can do.")
            : new GuideText("read.done", "It is a {product}, with {settings}.", ("product", now.Info.FullName), ("settings", settings == 1 ? "1 setting" : $"{settings} settings")), now);
    }

    // Reads it, and shows what it is asked. The device can be another object afterwards.
    private static async Task<Device> ReadNowAsync(Device device, GuideContext g)
    {
        var (network, address) = (device.Network, device.Address);
        var started = false;
        while (true)
        {
            var done = await g.WorkAsync(("read.work", "Reading it…"), ReadAsync).ConfigureAwait(false);
            if (done.Device is { } now) return now;
            // That it sleeps may only have come out now.
            await g.WaitForAsync(new GuideText("read.wake", "Wake {device} now. It is asleep to save its battery.", ("device", device.Name)), async ct =>
            {
                while (Now()?.Reading.State == ReadingState.WaitingToWake) await Task.Delay(150, ct).ConfigureAwait(false);
                return Result.Success();
            }, null, WakeHint(device)).ConfigureAwait(false);
        }

        Device? Now() => network.Devices.FirstOrDefault(d => d.Address == address);

        // Until it is read, or until it has to be woken: then there is no device in the answer.
        async Task<Result<(Device? Device, bool Sleeps)>> ReadAsync(CancellationToken ct)
        {
            DeviceReading? told = null;
            if (!started && Now() is { Reading.IsRunning: false } first && network.ReadDevices([first]) is { IsFailure: true } refused) return refused.Error!;
            started = true;
            while (true)
            {
                if (Now() is not { } d) return Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device is not in this network any more.");
                switch (d.Reading)
                {
                    case { State: ReadingState.WaitingToWake }: return (null, true);
                    case { State: ReadingState.Reading } r when r != told:
                        told = r;
                        g.Say(r.Step is { } step ? new GuideText("read.step", "Reading: {step}", ("step", step)) : ("read.work", "Reading it…"));
                        g.Report(r.Progress);
                        break;
                    case { State: ReadingState.Read }: return (d, false);
                    case { State: ReadingState.Failed or ReadingState.NotRead } r:
                        started = false; // "try again" starts over
                        return Error.Unavailable(DeviceProtocolsErrors.Unreachable, r.Problem ?? $"{d.Name} could not be read.");
                }
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Asks for the arguments, wakes the device and does it.</summary>
    private static async Task RunAsync(Device device, DeviceFunction function, GuideContext g)
    {
        var values = function.Arguments.Count == 0 ? [] : await g.AskAsync(function.Label, function.Arguments).ConfigureAwait(false);
        await WakeAsync(device, g).ConfigureAwait(false);
        var done = await g.WorkAsync(function.Label, ct => function.InvokeAsync(values, ct)).ConfigureAwait(false);
        g.Done(done.Message, done.Data);
    }

    /// <summary>Waits until a sleeping device is awake. Does nothing for others.</summary>
    public static Task WakeAsync(Device device, GuideContext g) => device.Link.IsAwake ? Task.CompletedTask
        : g.WaitForAsync(new GuideText("wake", "Wake {device} now.", ("device", device.Name)), device.Link.WaitUntilAwakeAsync, null, WakeHint(device));

    private static GuideText WakeHint(Device device) => device.Info.Instructions.WakeUp is { } own ? own
        : ("wake.hint", "It usually wakes when you press its button once. Otherwise see its manual.");

    private static async Task LearnAsync(Device device, ICodeSlots codes, GuideContext g)
    {
        var slot = codes.Slots.FirstOrDefault(s => s.IsUsed == false)?.Number ?? codes.Slots.FirstOrDefault(s => s.IsUsed is null)?.Number;
        var options = codes.Slots.ToDictionary(s => (long)s.Number, s => s.IsUsed == true ? $"Slot {s.Number} (in use)" : $"Slot {s.Number}");
        var asked = await g.AskAsync(("learn.slot", "Which slot do you want to use? A slot that is in use is overwritten."),
            [new FunctionArgument("slot", ArgumentKind.Number, "Slot") { Options = options, Default = slot }]).ConfigureAwait(false);
        var chosen = asked!.Whole("slot")!.Value;
        GuideText hint = codes.LearnHint is { } own ? own : ("learn.hint", "Hold the tag at the reader, or type the code.");
        var code = await g.WaitForAsync(("learn.read", "Show the new tag or code to the device."), codes.ReadNextAsync, TimeSpan.FromMinutes(2), hint).ConfigureAwait(false);
        await WakeAsync(device, g).ConfigureAwait(false);
        await g.WorkAsync(("learn.store", "Storing it…"), ct => codes.StoreAsync(chosen, code, ct)).ConfigureAwait(false);
        g.Done(new GuideText("learn.done", "It is in slot {slot} now.", ("slot", chosen)), chosen);
    }

    private static async Task CheckAsync(Device device, GuideContext g)
    {
        List<GuideText> facts = [];
        if (device.State(StateNames.Battery)?.Number is { } battery) facts.Add(new GuideText("check.battery", "The battery is at {level} %.", ("level", battery)));
        if (device.LastSeen is { } seen) facts.Add(new GuideText("check.seen", "It was last heard at {time} (UTC).", ("time", seen.UtcDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture))));
        await g.ShowAsync(("check.start", "Let us find out whether the device can be reached."), facts).ConfigureAwait(false);
        await WakeAsync(device, g).ConfigureAwait(false);
        var found = await g.TryWorkAsync(("check.ping", "Asking the device whether it is there…"), device.Link.PingAsync).ConfigureAwait(false);
        if (!found)
        {
            await g.ShowAsync(("check.hints", "The device does not answer. Try these, one after the other."),
                ("check.hint.power", "Check its power: a fresh battery, or whether the fuse or a switch is off."),
                ("check.hint.closer", "Move it closer to the controller, or put a device that is always on between them."),
                ("check.hint.reset", "When it was reset it forgot the network. Remove it, and add it again.")).ConfigureAwait(false);
            if (!await g.TryWorkAsync(("check.again", "Asking once more…"), device.Link.PingAsync).ConfigureAwait(false))
                g.Fail(Error.Unavailable(DeviceProtocolsErrors.Unreachable, $"{device.Name} still does not answer. If it is broken, replace it: the new one gets its name and place."));
        }
        g.Done(device.State(StateNames.BatteryLow)?.Flag == true
            ? ("check.battery.low", "The device answers, but its battery is low.")
            : ("check.ok", "The device answers. Everything looks fine."));
    }
}
