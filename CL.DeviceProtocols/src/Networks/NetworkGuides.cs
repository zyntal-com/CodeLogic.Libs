using System.Collections;
using CL.DeviceProtocols.Guides;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

/// <summary>The guides of a network: "add", "replace" and "remove" a device. They are the same for every protocol.</summary>
public sealed class NetworkGuides : IReadOnlyCollection<Guide>
{
    private readonly Network _network;
    private readonly Guide[] _all;

    internal NetworkGuides(Network network)
    {
        _network = network;
        List<Guide> all =
        [
            new("add", ("add", "Add a device"), AddAsync),
            new("replace", ("replace", "Replace a broken device"), ReplaceAsync),
            new("remove", ("remove", "Remove a device"), RemoveAsync),
        ];
        if (network.CanExpectDevices) all.Add(new("expect", ("expect", "Add by the code on the box"), ExpectAsync));
        _all = [.. all];
    }

    /// <inheritdoc/>
    public int Count => _all.Length;

    /// <inheritdoc/>
    public IEnumerator<Guide> GetEnumerator() => ((IEnumerable<Guide>)_all).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Starts a guide by name. When it runs for this network already, that one is returned.</summary>
    /// <param name="name">"add", "replace" or "remove", in any case.</param>
    /// <param name="given">Values that need not be asked for, or null: <c>product</c> (the ID of a <see cref="DeviceEntry"/>) for "add", <c>device</c> (the address) for "replace".</param>
    public Result<GuideRun> Start(string name, DeviceArguments? given = null) => _all.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } guide
        ? _network.GuideRuns.Start(guide, _network.Name, given)
        : Error.NotFound(DeviceProtocolsErrors.GuideNotFound, $"The network has no guide \"{name}\".");

    private async Task AddAsync(GuideContext g)
    {
        // The product is only known in advance when the application lets people pick it.
        var asked = await g.AskAsync(("add.product", "Which product is it? Leave it empty when you do not know: it is recognised once it joined."),
            [new FunctionArgument("product", ArgumentKind.Text, "Product") { IsOptional = true, Description = "Its ID in the catalogue, e.g. wintop/mini-keypad-rfid." }], canSkip: true).ConfigureAwait(false);
        var entry = asked?.Text("product") is { } id ? _network.KnownProduct(id) : null;
        var added = await JoinAsync(g, entry?.Create().Info.Instructions.Add, (request, ct) => _network.AddDeviceAsync(request, ct)).ConfigureAwait(false);
        await added.Device.Setup.RunAsync(g).ConfigureAwait(false);
    }

    private async Task ExpectAsync(GuideContext g)
    {
        var asked = await g.AskAsync(("expect.code", "Type the code of the QR code on the device or its box, or the 40 digits next to it."),
            [new FunctionArgument("code", ArgumentKind.Text, "Code")]).ConfigureAwait(false);
        var expected = await _network.ExpectDeviceAsync(asked!.Text("code")!).ConfigureAwait(false);
        if (expected.IsFailure) g.Fail(expected.Error!);
        g.Done(("expect.done", "Give the device power now. It joins by itself, which can take some minutes. It stays on the list until then."));
    }

    private async Task ReplaceAsync(GuideContext g)
    {
        var dead = _network.Devices.Where(d => !d.IsOnline).ToList();
        if (dead.Count == 0) g.Fail(Error.Conflict(DeviceProtocolsErrors.Refused, "Every device answers, so there is none to replace."));
        var asked = await g.AskAsync(("replace.which", "Which device is broken?"), [new FunctionArgument("device", ArgumentKind.Text, "Device")
        {
            Description = string.Join(", ", dead.Select(d => $"{d.Address} = {d.Path}")), Default = dead[0].Address,
        }]).ConfigureAwait(false);
        var old = dead.FirstOrDefault(d => d.Address == asked!.Text("device"));
        if (old is null) g.Fail(Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "There is no broken device with this address."));
        var added = await JoinAsync(g, null, (request, ct) => _network.ReplaceDeviceAsync(old, request, ct)).ConfigureAwait(false);
        await added.Device.Setup.RunAsync(g).ConfigureAwait(false);
    }

    private async Task<AddedDevice> JoinAsync(GuideContext g, string? instructions, Func<AddDeviceRequest, CancellationToken, Task<Result<AddedDevice>>> join)
    {
        AddedDevice? joined = null;
        // Once it joined, stopping does not take it out again: that needs the person, so ask.
        g.OnCancel(async c =>
        {
            if (joined is null || await c.ChooseAsync(new GuideText("add.keep", "{device} is in the network already. Keep it?", ("device", joined.Device.Name)), (true, "Keep it"), (false, "Remove it")).ConfigureAwait(false)) return;
            await c.WaitForAsync(("add.remove", "Press the button of the device once more to remove it."), async ct => await _network.RemoveDeviceAsync(null, ct).ConfigureAwait(false) is var r && r.IsFailure ? r.Error! : Result.Success(), null, HintRemove(joined.Device)).ConfigureAwait(false);
        });
        var timeout = TimeSpan.FromMinutes(2);
        GuideText hint = instructions is { } own ? own : ("add.hint", "Most devices join when you press their button once or three times quickly. Otherwise see the manual.");
        var added = await g.WaitForAsync(("add.press", "Press the button of the new device."), async ct =>
        {
            var r = await join(new AddDeviceRequest
            {
                Timeout = timeout,
                Progress = stage =>
                {
                    if (stage == AddDeviceStage.Joining) g.Say(("add.joining", "Found it. Connecting…"), isWork: true);
                    else if (stage == AddDeviceStage.Reading) g.Say(("add.reading", "It joined. Reading what it can do…"), isWork: true);
                },
                AskCodeAsync = async (what, stop) => (await g.AskAsync(("add.code", "Type the code that is printed on the device or its box."),
                    [new FunctionArgument("code", ArgumentKind.Text, "Code") { Description = what }], canSkip: true, cancellationToken: stop).ConfigureAwait(false))?.Text("code"),
            }, ct).ConfigureAwait(false);
            if (r.IsSuccess) joined = r.Value;
            return r;
        }, timeout, hint).ConfigureAwait(false);
        if (added.SecurityFailed)
            await g.ShowAsync(("add.unsafe", "The device joined, but the secure connection failed. It works, but others could listen in. To make it safe, remove it and add it again.")).ConfigureAwait(false);
        if (!added.IsReady)
            await g.ShowAsync(("add.asleep", "The device went to sleep before it was read completely. Wake it now, then go on."), added.Device.Info.Instructions.WakeUp is { } wake ? [wake] : []).ConfigureAwait(false);
        return added;
    }

    private async Task RemoveAsync(GuideContext g)
    {
        var name = await g.WaitForAsync(("remove.press", "Press the button of the device that you want to remove."), async ct =>
        {
            var r = await _network.RemoveDeviceAsync(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
            return r.IsFailure ? (Result<string>)r.Error! : r.Value ?? "";
        }, TimeSpan.FromMinutes(1), ("remove.hint", "It is usually the same as for adding it.")).ConfigureAwait(false);
        g.Done(name.Length > 0 ? new GuideText("remove.done", "{device} was removed.", ("device", name))
            : ("remove.other", "This device was not in this network. It is reset now, and can be added."));
    }

    private static GuideText HintRemove(Device device) => device.Info.Instructions.Remove is { } own ? own : ("remove.hint", "It is usually the same as for adding it.");
}
