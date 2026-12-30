using System.Collections.Concurrent;
using CL.DeviceProtocols;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Demo.Simulation;

/// <summary>A device and what it can do.</summary>
internal sealed record SimulatedDevice(Device Device, Func<SimulatedLink, IEnumerable<IDeviceCapability>> Can)
{
    public string? Product { get; init; }
    public bool Sleeps { get; init; }
    public bool IsBroken { get; init; }
    public bool Weak { get; init; }
    public DeviceInfo? Unknown { get; init; }
    /// <summary>What it turns out to be when it is read; until then nobody knows it.</summary>
    public Func<SimulatedDevice>? Really { get; init; }
}

/// <summary>A setting of a made-up Zigbee device: an attribute.</summary>
internal sealed record SimulatedAttribute(string Name, long Min = 0, long Max = 255) : SettingAddress(ProtocolNames.Zigbee)
{
    public override object Key => Name;
    public override (long Min, long Max)? Range => (Min, Max);
}

internal sealed class SimulatedLink : DeviceLink
{
    private readonly SimulatedNetwork _network;
    private readonly SimulatedDevice _made;
    private readonly List<IDeviceCapability> _can;
    private readonly ConcurrentDictionary<object, object?> _settings = new();
    private readonly ConcurrentDictionary<string, (object? Value, DateTimeOffset At)> _values = new();
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _online, _awake;
    private DateTimeOffset _seen = DateTimeOffset.UtcNow;

    public SimulatedLink(SimulatedNetwork network, string address, SimulatedDevice made)
    {
        (_network, Address, _made, _online) = (network, address, made, !made.IsBroken);
        if (made.IsBroken) _seen = DateTimeOffset.UtcNow.AddDays(-3);
        _can = [.. made.Can(this)];
        Attach(made.Device);
        foreach (var s in made.Device.Settings.Defined) if (s.Default is { } d) _settings.TryAdd(s.Addresses[0].Key, d is >= int.MinValue and <= int.MaxValue ? (int)d : d);
    }

    public string? Product => _made.Product;
    public bool Weak => _made.Weak;
    public override Network Network => _network;
    public override string Address { get; }
    public override Version? Firmware => new(2, 5);
    public Func<SimulatedDevice>? Really => _made.Really;
    public DeviceReading? Now { get; set; }
    public override DeviceReading Reading => Now ?? base.Reading;
    public override PowerSource? Power => _made.Really is not null ? null : _made.Sleeps || _can.OfType<IBattery>().Any() ? PowerSource.Battery : PowerSource.Mains;
    public override bool IsReady => _made.Really is null;
    public override bool IsOnline => _online;
    public override bool IsSleeping => _made.Sleeps;
    public override bool IsAwake => !_made.Sleeps || _awake;
    public override DateTimeOffset? LastSeen => _seen;
    public override IEnumerable<IDeviceCapability> Capabilities => _can;
    public override DeviceInfo DescribeUnknown() => _made.Unknown ?? base.DescribeUnknown();

    // ── Values ──────────────────────────────────────────────────────────────

    public T? Get<T>(string name) => _values.TryGetValue(name, out var v) && v.Value is T t ? t : default;
    public DateTimeOffset? At(string name) => _values.TryGetValue(name, out var v) ? v.At : null;

    public void Set(string name, object? value, bool tell = true)
    {
        _values[name] = (value, DateTimeOffset.UtcNow);
        _seen = DateTimeOffset.UtcNow;
        if (tell) _network.Tell(this);
    }

    /// <summary>A command on its way: it takes a moment, needs a device that answers, and waits for one that sleeps.</summary>
    public async Task<Result> SendAsync(string what, Action act, CancellationToken ct)
    {
        _network.Write($"» {Device.Name}: {what}");
        if (!_online)
        {
            await Task.Delay(800, ct);
            return Error.Unavailable(DeviceProtocolsErrors.Unreachable, $"{Device.Name} does not answer.");
        }
        await WaitUntilAwakeAsync(ct);
        await Task.Delay(60 + Random.Shared.Next(60), ct);
        act();
        _network.Write($"« {Device.Name}: done");
        return Result.Success();
    }

    // ── Settings: any kind of address will do ───────────────────────────────

    public override bool Has(SettingAddress address) => address is not CL.DeviceProtocols.Protocols.ZWave.Devices.ZWaveParameter p || p.AppliesTo(new(null, Firmware));
    public override object? Read(SettingAddress address) => _settings.GetValueOrDefault(address.Key);
    public override Task<Result> WriteAsync(DeviceSetting setting, SettingAddress address, object value, CancellationToken cancellationToken) =>
        SendAsync($"{setting.Label} = {value}", () => _settings[address.Key] = value, cancellationToken);
    public override Task<Result> RefreshAsync(SettingAddress address, CancellationToken cancellationToken) => SendAsync("read a setting", () => { }, cancellationToken);
    public override Task<Result> PingAsync(CancellationToken cancellationToken) => SendAsync("are you there?", () => { }, cancellationToken);

    public override async Task<Result> WaitUntilAwakeAsync(CancellationToken cancellationToken)
    {
        if (!IsAwake) await _wake.Task.WaitAsync(cancellationToken);
        return Result.Success();
    }

    // ── What a person does to it ────────────────────────────────────────────

    public IReadOnlyList<SimulatedEvent> Events
    {
        get
        {
            List<SimulatedEvent> all = [];
            if (_made.Sleeps) all.Add(new("wake", _awake ? "It is awake" : "Wake it"));
            foreach (var c in _can.OfType<SimulatedDetector>()) all.Add(new($"flag:{c.State}", c.Say(Get<bool?>(c.State) == true)));
            foreach (var b in _can.OfType<SimulatedButtons>().SelectMany(b => b.Buttons))
            {
                all.Add(new($"button:{b.Number}:1", $"Press {b.Label}"));
                all.Add(new($"button:{b.Number}:2", $"Press {b.Label} twice"));
            }
            if (_can.OfType<SimulatedSlots>().Any()) all.AddRange([new("key:1", "Away, with a tag it knows"), new("key:2", "Home, with a tag it knows"), new("tag:04A1B2C3D45E80", "Hold a blue tag at it"), new("tag:07F1E2D3C4B5A6", "Hold a red tag at it")]);
            if (_can.OfType<SimulatedSensor>().Any(s => s.Has(StateNames.Temperature))) all.AddRange([new("warmer", "2 °C warmer"), new("colder", "2 °C colder")]);
            all.Add(new("power", _online ? "Take its power away" : "Give it power"));
            return all;
        }
    }

    public bool Do(string id)
    {
        var parts = id.Split(':');
        switch (parts)
        {
            case ["wake"]:
                _ = WakeAsync();
                return true;
            case ["power"]:
                _online = !_online;
                if (_online) _seen = DateTimeOffset.UtcNow;
                _network.Online(this, _online);
                return true;
            case ["flag", var state] when _online:
                Set(state, Get<bool?>(state) != true);
                return true;
            case ["button", var n, var presses] when _online:
                _network.Button(this, int.Parse(n), ButtonAction.Pressed, int.Parse(presses));
                return true;
            case ["tag", var tag] when _online && _can.OfType<SimulatedSlots>().FirstOrDefault() is { } slots:
                slots.Show(tag);
                return true;
            case ["key", var key] when _online && _can.OfType<SimulatedSlots>().FirstOrDefault() is { } keypad:
                keypad.Show(keypad.Slots.First(x => x.IsUsed == true).Text!, int.Parse(key));
                return true;
            case ["warmer" or "colder"] when _online:
                Set(StateNames.Temperature, Math.Round((Get<double?>(StateNames.Temperature) ?? 20) + (parts[0] == "warmer" ? 2 : -2), 1));
                return true;
            default: return false;
        }
    }

    private async Task WakeAsync()
    {
        _awake = true;
        var woken = Interlocked.Exchange(ref _wake, new(TaskCreationOptions.RunContinuationsAsynchronously));
        _seen = DateTimeOffset.UtcNow;
        woken.TrySetResult();
        await Task.Delay(10_000);
        _awake = false;
    }

    internal void Key(int number, int slot) => _network.Button(this, number, ButtonAction.Pressed, 1, slot);
    internal void Notice(string name, object data) => _network.Notice(this, name, data);

    /// <summary>What changes by itself.</summary>
    public void Live(Random random)
    {
        foreach (var c in _can.OfType<ILive>()) c.Live(random);
    }
}

internal interface ILive { void Live(Random random); }
