using System.Collections.Concurrent;
using CL.DeviceProtocols;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Demo.Simulation;

// What the simulated devices can do. They keep their values in the link, so that a change is told like one of a real device.

internal class SimulatedSwitch(SimulatedLink link, byte endpoint = 0) : ISwitch
{
    private string On => $"on{endpoint}";
    protected SimulatedLink Link => link;
    public byte Endpoint => endpoint;
    public virtual DateTimeOffset? UpdatedAt => link.At(On);
    public virtual bool? IsOn => link.Get<bool?>(On) ?? false;
    public virtual Task<Result> TurnOnAsync(CancellationToken cancellationToken = default) => link.SendAsync("turn on", () => link.Set(On, true), cancellationToken);
    public virtual Task<Result> TurnOffAsync(CancellationToken cancellationToken = default) => link.SendAsync("turn off", () => link.Set(On, false), cancellationToken);

    /// <summary>How much of it is on, from 0 to 1.</summary>
    public virtual double Share => IsOn == true ? 1 : 0;
}

internal sealed class SimulatedDimmer(SimulatedLink link) : SimulatedSwitch(link), IDimmer
{
    public int? Level => Link.Get<int?>("level") ?? 0;
    public override DateTimeOffset? UpdatedAt => Link.At("level");
    public override bool? IsOn => Level > 0;
    public override double Share => (Level ?? 0) / 100.0;
    public Task<Result> SetLevelAsync(int level, TimeSpan? duration = null, CancellationToken cancellationToken = default) => level is < 0 or > 100
        ? Task.FromResult<Result>(Error.Validation(DeviceProtocolsErrors.Invalid, "The brightness is from 0 to 100."))
        : Link.SendAsync($"brightness {level} %", () => { if (level > 0) Link.Set("last", level, false); Link.Set("level", level); }, cancellationToken);
    public override Task<Result> TurnOnAsync(CancellationToken cancellationToken = default) => SetLevelAsync(Link.Get<int?>("last") ?? 80, null, cancellationToken);
    public override Task<Result> TurnOffAsync(CancellationToken cancellationToken = default) => SetLevelAsync(0, null, cancellationToken);
}

/// <summary>Measures what a switch or a dimmer uses.</summary>
internal sealed class SimulatedMeter(SimulatedLink link, SimulatedSwitch of, double watts) : IMeter, ILive
{
    private string Used => $"kwh{of.Endpoint}";
    public byte Endpoint => of.Endpoint;
    public DateTimeOffset? UpdatedAt => link.At(Used) ?? of.UpdatedAt;
    public double? Power => Math.Round(watts * of.Share * (1 + link.Get<double>("wobble") / 50), 1);
    public double? Energy => Math.Round(link.Get<double>(Used) + 3.2, 3);
    public IReadOnlyList<Reading> Readings => [new(StateNames.Power, "Power", Power, "W", UpdatedAt), new(StateNames.Energy, "Energy", Energy, "kWh", UpdatedAt)];
    public Task<Result> ResetAsync(CancellationToken cancellationToken = default) => link.SendAsync("count from zero", () => link.Set(Used, -3.2), cancellationToken);

    public void Live(Random random)
    {
        if (of.Share == 0) return;
        link.Set("wobble", random.NextDouble() * 2 - 1, false);
        link.Set(Used, link.Get<double>(Used) + watts * of.Share * 5 / 3_600_000);
    }
}

internal sealed class SimulatedColor(SimulatedLink link) : IColorLight
{
    public byte Endpoint => 0;
    public DateTimeOffset? UpdatedAt => link.At("color");
    public string? Color => link.Get<string>("color") ?? "ffb347";
    public Task<Result> SetColorAsync(string color, CancellationToken cancellationToken = default) => color?.TrimStart('#') is { Length: 6 } hex && hex.All(char.IsAsciiHexDigit)
        ? link.SendAsync($"colour {hex}", () => link.Set("color", hex.ToLowerInvariant()), cancellationToken)
        : Task.FromResult<Result>(Error.Validation(DeviceProtocolsErrors.Invalid, "A colour is six hexadecimal digits, e.g. ff8800."));
}

internal sealed class SimulatedCover(SimulatedLink link) : ICover
{
    private int _move;
    public byte Endpoint => 0;
    public DateTimeOffset? UpdatedAt => link.At("position");
    public int? Position => link.Get<int?>("position") ?? 100;
    public Task<Result> OpenAsync(CancellationToken cancellationToken = default) => SetPositionAsync(100, cancellationToken);
    public Task<Result> CloseAsync(CancellationToken cancellationToken = default) => SetPositionAsync(0, cancellationToken);
    public Task<Result> StopAsync(CancellationToken cancellationToken = default) => link.SendAsync("stop", () => Interlocked.Increment(ref _move), cancellationToken);

    public Task<Result> SetPositionAsync(int position, CancellationToken cancellationToken = default) => position is < 0 or > 100
        ? Task.FromResult<Result>(Error.Validation(DeviceProtocolsErrors.Invalid, "The position is from 0 to 100."))
        : link.SendAsync($"move to {position} %", () =>
        {
            var mine = Interlocked.Increment(ref _move);
            _ = Task.Run(async () =>
            {
                while (mine == Volatile.Read(ref _move) && Position is { } at && at != position)
                {
                    await Task.Delay(400);
                    if (mine == Volatile.Read(ref _move)) link.Set("position", position > at ? Math.Min(at + 10, position) : Math.Max(at - 10, position));
                }
            });
        }, cancellationToken);
}

internal sealed class SimulatedLock(SimulatedLink link) : ILock
{
    public byte Endpoint => 0;
    public DateTimeOffset? UpdatedAt => link.At("locked");
    public bool? IsLocked => link.Get<bool?>("locked") ?? true;
    public Task<Result> LockAsync(CancellationToken cancellationToken = default) => link.SendAsync("lock", () => link.Set("locked", true), cancellationToken);
    public Task<Result> UnlockAsync(CancellationToken cancellationToken = default) => link.SendAsync("unlock", () => link.Set("locked", false), cancellationToken);
}

internal sealed class SimulatedThermostat(SimulatedLink link) : IThermostat, ILive
{
    public byte Endpoint => 0;
    public DateTimeOffset? UpdatedAt => link.At("target");
    public double? Temperature => Math.Round(link.Get<double?>("room") ?? 20.5, 1);
    public double? TargetTemperature => link.Get<double?>("target") ?? 21;
    public string? Unit => "°C";
    public double? Min => 4;
    public double? Max => 28;
    public IReadOnlyDictionary<long, string> Modes { get; } = new Dictionary<long, string>();
    public long? Mode => null;
    public Task<Result> SetTemperatureAsync(double temperature, CancellationToken cancellationToken = default) => temperature is < 4 or > 28
        ? Task.FromResult<Result>(Error.Validation(DeviceProtocolsErrors.Invalid, "The temperature must be between 4 and 28."))
        : link.SendAsync($"{temperature} °C", () => link.Set("target", temperature), cancellationToken);
    public Task<Result> SetModeAsync(long mode, CancellationToken cancellationToken = default) => Task.FromResult<Result>(Error.Validation(DeviceProtocolsErrors.NotSupported, "It has no modes."));

    public void Live(Random random)
    {
        var (now, want) = (link.Get<double?>("room") ?? 20.5, TargetTemperature!.Value);
        if (Math.Abs(now - want) > 0.05) link.Set("room", now + Math.Sign(want - now) * 0.1);
    }
}

internal sealed class SimulatedSensor(SimulatedLink link, params (string State, string Name, double Start, string Unit, double Wobble)[] what) : ISensor, ILive
{
    public byte Endpoint => 0;
    public bool Has(string state) => what.Any(w => w.State == state);
    public IReadOnlyList<Reading> Readings => [.. what.Select(w => new Reading(w.State, w.Name, link.Get<double?>(w.State) ?? w.Start, w.Unit, link.At(w.State)))];

    public void Live(Random random)
    {
        if (link.IsSleeping || random.Next(4) != 0) return;
        var w = what[random.Next(what.Length)];
        link.Set(w.State, Math.Round(Math.Max(0, (link.Get<double?>(w.State) ?? w.Start) + (random.NextDouble() - 0.5) * w.Wobble), 1));
    }
}

internal sealed class SimulatedDetector(SimulatedLink link, string state, string name, string yes, string no, string begin, string end) : IDetector
{
    public string State => state;
    public string Say(bool active) => active ? end : begin;
    public byte Endpoint => 0;
    public IReadOnlyList<Detection> Detections => [new(state, name, link.Get<bool?>(state) ?? false, link.Get<bool?>(state) == true ? yes : no, link.At(state))];
}

internal sealed class SimulatedButtons(int count, IReadOnlyList<DeviceButton>? names = null) : IButtons
{
    public byte Endpoint => 0;
    public IReadOnlyList<DeviceButton> Buttons { get; } = names is { Count: > 0 } ? names : [.. Enumerable.Range(1, count).Select(n => new DeviceButton(n, count == 1 ? "the button" : $"Button {n}"))];
}

/// <summary>The groups of a wall switch or remote, which other devices can be put in.</summary>
internal sealed class SimulatedLinks(SimulatedLink link) : ILinks
{
    private readonly ConcurrentDictionary<int, List<Device>> _targets = new();

    public byte Endpoint => 0;

    public IReadOnlyList<LinkGroup> Groups =>
    [
        new(2, "Switched on and off with it", 5, false, Targets(2)),
        new(3, "Dimmed with it", 5, false, Targets(3)),
    ];

    private List<LinkTarget> Targets(int group)
    {
        var list = _targets.GetOrAdd(group, _ => []);
        lock (list) return [.. list.Select(d => new LinkTarget(d.Address, d, null, d.Name))];
    }

    public Result CanLink(int group, Device target, byte? targetEndpoint = null) =>
        group is not (2 or 3) ? Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "It has no such group.")
        : target.Key == link.Device.Key ? Error.Validation(DeviceProtocolsErrors.Invalid, "A device cannot control itself.")
        : target.As<ISwitch>() is null ? Error.Validation(DeviceProtocolsErrors.Invalid, "It has nothing that can be switched.")
        : group == 3 && target.As<IDimmer>() is null ? Error.Validation(DeviceProtocolsErrors.Invalid, "It cannot be dimmed.")
        : Result.Success();

    public async Task<Result> LinkAsync(int group, Device target, byte? targetEndpoint = null, CancellationToken cancellationToken = default)
    {
        if (CanLink(group, target) is { IsFailure: true } no) return no;
        return await link.SendAsync($"control {target.Name}", () =>
        {
            var list = _targets.GetOrAdd(group, _ => []);
            lock (list) if (!list.Contains(target)) list.Add(target);
        }, cancellationToken);
    }

    public Task<Result> UnlinkAsync(int group, LinkTarget target, CancellationToken cancellationToken = default) =>
        link.SendAsync($"no longer control {target.Name}", () =>
        {
            var list = _targets.GetOrAdd(group, _ => []);
            lock (list) list.RemoveAll(d => d.Address == target.Address);
        }, cancellationToken);
}

internal sealed class SimulatedBattery(SimulatedLink link, int level) : IBattery
{
    public byte Endpoint => 0;
    public int? Level => link.Get<int?>("battery") ?? level;
    public bool? IsLow => Level < 15;
}

internal sealed class SimulatedSlots(SimulatedLink link) : ICodeSlots, IButtons, IStatus
{
    public IReadOnlyList<DeviceButton> Buttons { get; } = [new(1, "Away"), new(2, "Home")];
    public bool NeedsCode => true;
    public string Name => "Alarm";
    public string ActiveText => "Armed";
    public string InactiveText => "Disarmed";
    public bool? IsActive => link.Get<bool>("status");
    public Task<Result> SetAsync(bool active, CancellationToken cancellationToken = default) => link.SendAsync($"alarm {(active ? "armed" : "disarmed")}", () => link.Set("status", active), cancellationToken);

    private readonly Dictionary<int, string> _stored = new() { [1] = "0102030405060708" };
    private TaskCompletionSource<string>? _waiting;
    public byte Endpoint => 0;
    public IReadOnlyList<CodeSlot> Slots { get { lock (_stored) return [.. Enumerable.Range(1, 10).Select(n => new CodeSlot(n, _stored.ContainsKey(n), _stored.GetValueOrDefault(n)))]; } }
    public bool CanLearn => true;
    public string? LearnHint => null;
    private CodeUse? _last;
    public CodeUse? LastUse => _last is { Slot: null } l && Slots.FirstOrDefault(s => s.Text == l.Text) is { } now ? l with { Slot = now.Number } : _last;

    public async Task<Result<string>> ReadNextAsync(CancellationToken cancellationToken = default)
    {
        var mine = _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try { return await mine.Task.WaitAsync(cancellationToken); }
        catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Learning was cancelled."); }
    }

    public void Show(string tag, int key = 2)
    {
        int slot;
        lock (_stored) slot = _stored.FirstOrDefault(s => s.Value == tag).Key;
        _last = new CodeUse(DateTimeOffset.UtcNow, slot > 0 ? slot : null, tag) { Button = slot > 0 ? Buttons[key - 1].Label : null };
        if (slot > 0)
        {
            link.Notice("credentialUsed", new { slot });
            link.Set("status", key == 1);
            link.Key(key, slot);
        }
        else
        {
            link.Notice("credentialRead", new { slot = (int?)null });
            _waiting?.TrySetResult(tag);
        }
    }

    public Task<Result> StoreAsync(int slot, string code, CancellationToken cancellationToken = default) => slot is < 1 or > 10
        ? Task.FromResult<Result>(Error.Validation(DeviceProtocolsErrors.Invalid, "Slots are 1 to 10."))
        : link.SendAsync($"store a tag in slot {slot}", () => { lock (_stored) _stored[slot] = code; }, cancellationToken);

    public Task<Result> ClearAsync(int slot, CancellationToken cancellationToken = default) => link.SendAsync($"clear slot {slot}", () => { lock (_stored) _stored.Remove(slot); }, cancellationToken);
}
