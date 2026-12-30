using CL.DeviceProtocols;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;

namespace DeviceProtocols.Tests.Common;

// A protocol that does not exist, with devices in memory. What works with it needs nothing of Z-Wave.

internal sealed record MadeUpConnection(string Model) : DeviceConnection("madeup");

internal sealed record MadeUpAddress(string Attribute, bool HasNumbers = true) : SettingAddress("madeup")
{
    public override object Key => Attribute;
    public override (long Min, long Max)? Range => HasNumbers ? (0, 255) : null;
}

internal class MadeUpNetwork(NetworkSetup setup) : Network(setup)
{
    public List<MadeUpLink> All { get; } = [];
    public Queue<MadeUpLink> Joining { get; } = new();
    public TaskCompletionSource ButtonPressed { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool AsksForCode { get; init; }
    public string? Code { get; private set; }
    public List<string> Removed { get; } = [];
    public string? NextToRemove { get; set; }

    public override string Protocol => "madeup";
    public override bool IsConnected => true;
    protected override string? NetworkId => "1";
    protected override IEnumerable<DeviceLink> Links => All;

    public MadeUpLink Add(string address, Device device)
    {
        var link = new MadeUpLink(this, address, device);
        All.Add(link);
        OnReady(link);
        return link;
    }

    public MadeUpLink Make(string address, Device device) => new(this, address, device);
    public void Reload() => LoadNames();
    public void Press(MadeUpLink link, int button) => OnButton(link, button, ButtonAction.Pressed, 1);
    public void Tell(MadeUpLink link) => OnValuesChanged(link);

    public override Task<Result> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(Result.Success());
    public override HealthStatus Health() => HealthStatus.Healthy("fine");
    public override Task StopAsync() => Task.CompletedTask;
    public override ValueTask DisposeAsync() => ValueTask.CompletedTask;

    protected override async Task<Result<AddedDevice>> AddAsync(AddDeviceRequest request, CancellationToken cancellationToken)
    {
        request.Progress?.Invoke(AddDeviceStage.Waiting);
        await ButtonPressed.Task.WaitAsync(cancellationToken);
        ButtonPressed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        request.Progress?.Invoke(AddDeviceStage.Joining);
        if (AsksForCode && request.AskCodeAsync is { } ask) Code = await ask("5 digits", cancellationToken);
        var link = Joining.Dequeue();
        All.Add(link);
        OnAdded(link);
        request.Progress?.Invoke(AddDeviceStage.Reading);
        OnReady(link);
        return new AddedDevice(link.Device, DeviceSecurity.Encrypted, false, true);
    }

    protected override Task<Result<AddedDevice>> ReplaceAsync(Device old, AddDeviceRequest request, CancellationToken cancellationToken) => AddAsync(request, cancellationToken);

    public override Task<Result<string?>> RemoveDeviceAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var link = All.First(l => l.Address == NextToRemove);
        OnRemoved(link);
        All.Remove(link);
        Removed.Add(link.Address);
        return Task.FromResult(Result<string?>.Success(link.Device.Name));
    }

    public override Task<Result> RefreshDeviceAsync(Device device, CancellationToken cancellationToken = default) => Task.FromResult(Result.Success());
    public override Task<Result> RemoveDeadDeviceAsync(Device device, CancellationToken cancellationToken = default) => Task.FromResult(Result.Success());
}

internal sealed class MadeUpLink : DeviceLink
{
    private readonly MadeUpNetwork _network;

    public MadeUpLink(MadeUpNetwork network, string address, Device device)
    {
        (_network, Address) = (network, address);
        Attach(device);
    }

    public Dictionary<string, object?> Values { get; } = [];
    public List<(string Attribute, object Value)> Written { get; } = [];
    public List<IDeviceCapability> Can { get; } = [];
    public bool Sleeps { get; set; }
    public TaskCompletionSource Woke { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Online { get; set; } = true;
    public Version? Version { get; set; }

    public override Network Network => _network;
    public override string Address { get; }
    public override Version? Firmware => Version;
    public override bool IsReady => true;
    public override bool IsOnline => Online;
    public override bool IsSleeping => Sleeps;
    public override IEnumerable<IDeviceCapability> Capabilities => Can;
    public override bool Has(SettingAddress address) => address is MadeUpAddress { Attribute: not "newer" } || (address is MadeUpAddress && Version >= new Version(2, 0));
    public override object? Read(SettingAddress address) => Values.GetValueOrDefault(((MadeUpAddress)address).Attribute);

    public override Task<Result> WriteAsync(DeviceSetting setting, SettingAddress address, object value, CancellationToken cancellationToken)
    {
        Values[((MadeUpAddress)address).Attribute] = value;
        Written.Add((((MadeUpAddress)address).Attribute, value));
        return Task.FromResult(Result.Success());
    }

    public override Task<Result> RefreshAsync(SettingAddress address, CancellationToken cancellationToken) => Task.FromResult(Result.Success());

    public override async Task<Result> WaitUntilAwakeAsync(CancellationToken cancellationToken)
    {
        await Woke.Task.WaitAsync(cancellationToken);
        Sleeps = false;
        return Result.Success();
    }

    public override Task<Result> PingAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Online ? Result.Success() : Error.Unavailable(DeviceProtocolsErrors.Unreachable, "No answer."));
}

internal sealed class MadeUpSwitch(MadeUpLink link, byte endpoint = 0) : ISwitch
{
    public byte Endpoint => endpoint;
    public bool? IsOn => link.Values.GetValueOrDefault($"on{endpoint}") as bool?;
    public List<bool> Switched { get; } = [];

    private Task<Result> SetAsync(bool on)
    {
        link.Values[$"on{endpoint}"] = on;
        Switched.Add(on);
        ((MadeUpNetwork)link.Network).Tell(link);
        return Task.FromResult(Result.Success());
    }

    public Task<Result> TurnOnAsync(CancellationToken cancellationToken = default) => SetAsync(true);
    public Task<Result> TurnOffAsync(CancellationToken cancellationToken = default) => SetAsync(false);
}

internal sealed class MadeUpMotion(MadeUpLink link) : IDetector
{
    public byte Endpoint => 0;
    public IReadOnlyList<Detection> Detections => [new(StateNames.Motion, "Motion", link.Values.GetValueOrDefault("motion") as bool?)];
}

internal sealed class MadeUpSlots : ICodeSlots
{
    public byte Endpoint => 0;
    public Dictionary<int, string> Stored { get; } = new() { [1] = "AAAA" };
    public TaskCompletionSource<string> Shown { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public IReadOnlyList<CodeSlot> Slots => [.. Enumerable.Range(1, 3).Select(n => new CodeSlot(n, Stored.ContainsKey(n), Stored.GetValueOrDefault(n)))];
    public bool CanLearn => true;
    public string? LearnHint => null;
    public async Task<Result<string>> ReadNextAsync(CancellationToken cancellationToken = default) => await Shown.Task.WaitAsync(cancellationToken);

    public Task<Result> StoreAsync(int slot, string code, CancellationToken cancellationToken = default)
    {
        Stored[slot] = code;
        return Task.FromResult(Result.Success());
    }

    public Task<Result> ClearAsync(int slot, CancellationToken cancellationToken = default)
    {
        Stored.Remove(slot);
        return Task.FromResult(Result.Success());
    }
}

/// <summary>A product with every part of its own.</summary>
internal sealed class MadeUpLamp : Device
{
    public static DeviceEntry Entry { get; } = new("acme/lamp", "Acme Lamp", () => new MadeUpLamp(), new MadeUpConnection("LAMP1"));

    public override LampInfo Info { get; } = new();
    public override LampSettings Settings { get; } = new();
    public override LampFunctions Functions { get; } = new();
    public override LampGuides Guides { get; } = new();

    internal sealed class LampInfo : DeviceInfo
    {
        public LampInfo()
        {
            Id = "acme/lamp";
            Vendor = new Vendor("Acme") { Homepage = "https://example.com" };
            Name = "Lamp";
            Category = DeviceCategory.Lighting;
            Instructions = new() { Add = "Press three times.", WakeUp = "Shake it." };
            Status = DeviceClassStatus.Written;
        }

        public override string? Description => Device.Firmware >= new Version(2, 0) ? "The new lamp" : "The old lamp";
    }

    internal sealed class LampSettings : DeviceSettings
    {
        public LampSettings()
        {
            PowerCut = Add(new DeviceSetting(nameof(PowerCut), new MadeUpAddress("power"))
            {
                Label = "After a power cut", Purpose = SettingPurpose.StateAfterPowerFailure, Default = 0, OnlyOptions = true,
                Options = new Dictionary<long, string> { [0] = "Off", [1] = "On" },
            });
            Speed = Add(new DeviceSetting(nameof(Speed), new MadeUpAddress("speed")) { Label = "Speed", Min = 1, Max = 10, Recommended = new(5, "It looks best.") });
            Fancy = Add(new DeviceSetting(nameof(Fancy), new MadeUpAddress("newer")) { Label = "Only in version 2" });
        }

        public DeviceSetting PowerCut { get; }
        public DeviceSetting Speed { get; }
        public DeviceSetting Fancy { get; }
    }

    internal sealed class LampFunctions : DeviceFunctions
    {
        public LampFunctions() => Add(new DeviceFunction("blink", "Blink", (a, _) =>
        {
            Blinked = a.Whole("times")!.Value;
            return Task.FromResult<Result<DeviceFunctionResult>>(new DeviceFunctionResult($"It blinked {Blinked} times."));
        }, new FunctionArgument("times", ArgumentKind.Number, "How often") { Min = 1, Max = 5 }));

        public int Blinked { get; private set; }
    }

    internal sealed class LampGuides : DeviceGuides
    {
        public LampGuides() => Add("dance", "Let it dance", async g =>
        {
            await g.ShowAsync("Put on some music.");
            g.Done("It danced.", Device);
        });
    }
}
