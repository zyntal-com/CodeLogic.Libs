using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Library;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Events;
using CodeLogic.Core.Results;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests.Zigbee;

/// <summary>A network with a simulated radio, in a folder of its own.</summary>
internal sealed class ZigbeeRig : IAsyncDisposable
{
    public string Folder { get; init; } = Path.Combine(Path.GetTempPath(), "cl-zigbee-" + Guid.NewGuid().ToString("n"));
    public SimulatedRadio Radio { get; set; } = new();
    public TestLogger Log { get; } = new();
    public EventBus Events { get; } = new();
    public List<ButtonEvent> Buttons { get; } = [];
    public List<StateChangedEvent> States { get; } = [];
    public ZigbeeNetwork Network { get; private set; } = null!;
    public IReadOnlyList<DeviceEntry> Catalog { get; init; } = [];
    public IReadOnlyList<CL.DeviceProtocols.Protocols.Zigbee.Devices.ZigbeeManufacturer> Manufacturers { get; init; } = CL.DeviceProtocols.Catalog.ZigbeeManufacturers.All;
    public Action<ZigbeeOptions>? Options { get; init; }
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromMilliseconds(400);

    public async Task<ZigbeeRig> StartAsync() { (await TryStartAsync()).ThrowIfFailure(); return this; }

    public Task<Result> TryStartAsync()
    {
        var config = new NetworkConfig { Name = "Garden", Protocol = ProtocolNames.Zigbee, Port = "simulated", ReconnectSeconds = 1 };
        Options?.Invoke(config.Zigbee);
        Network = new ZigbeeNetwork(config, new NetworkSetup("Garden", Folder) { Log = Log, Events = Events, Catalog = () => Catalog })
        {
            Manufacturers = Manufacturers,
            AdapterFactory = () => Task.FromResult<Result<(ZigbeeAdapter, AdapterInfo)>>((Radio, Radio.Info)), DriverOptions = new ZigbeeDriverOptions { ResponseTimeout = ResponseTimeout, PauseFactor = 0.001 },
        };
        Events.Subscribe<ButtonEvent>(e => { lock (Buttons) Buttons.Add(e); });
        Events.Subscribe<StateChangedEvent>(e => { lock (States) States.Add(e); });
        return Network.StartAsync();
    }

    /// <summary>Adds a device as a person does.</summary>
    public async Task<Device> AddAsync(SimulatedZigbeeDevice device)
    {
        var adding = Network.AddDeviceAsync(new AddDeviceRequest { Timeout = TimeSpan.FromSeconds(10), ReadTimeout = TimeSpan.FromSeconds(10) });
        await Until(() => { lock (Radio.Permits) return Radio.Permits.LastOrDefault() > 0; });
        Radio.Join(device);
        var added = (await adding).ValueOrThrow();
        Assert.True(added.IsReady, $"{added.Device.Reading}\n{Log.All}");
        return added.Device;
    }

    public static async Task Until(Func<bool> so, string? what = null)
    {
        for (var i = 0; i < 500; i++) { if (so()) return; await Task.Delay(10); }
        Assert.Fail(what ?? "It did not happen in time.");
    }

    public async ValueTask DisposeAsync()
    {
        if (Network is not null) await Network.DisposeAsync();
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); } catch (IOException) { }
    }

    // ── Devices ─────────────────────────────────────────────────────────────

    private static int _count;

    public static SimulatedZigbeeDevice Make(NodeKind kind, ushort maker = 0x1234)
    {
        var n = Interlocked.Increment(ref _count);
        return new(0x00158D0000000100 + (ulong)n, (ushort)(0x1000 + n), kind, maker);
    }

    public static SimulatedZigbeeDevice ColorBulb() => Make(NodeKind.Router).Named("Acme", "Bulb").Endpoint(1, 0x010D, [0, 3, 4, 5, 6, 8, 0x0300], [0x19])
        .Has(1, 6, 0, ZclType.Boolean, false).Has(1, 6, 0x4003, ZclType.Enum8, 255L).Has(1, 8, 0, ZclType.UInt8, 254L)
        .Has(1, 0x300, 3, ZclType.UInt16, 0L).Has(1, 0x300, 4, ZclType.UInt16, 0L).Has(1, 0x300, 7, ZclType.UInt16, 370L).Has(1, 0x300, 8, ZclType.Enum8, 2L)
        .Has(1, 0x300, 0x400A, ZclType.Bitmap16, 0x1FL).Has(1, 0x300, 0x400B, ZclType.UInt16, 153L).Has(1, 0x300, 0x400C, ZclType.UInt16, 500L);

    public static SimulatedZigbeeDevice Climate() => Make(NodeKind.EndDevice).Named("Acme", "Climate", 3).Endpoint(1, 0x0302, [0, 1, 3, 0x0402, 0x0405])
        .Has(1, 1, 0x21, ZclType.UInt8, 180L).Has(1, 0x0402, 0, ZclType.Int16, 2150L).Has(1, 0x0405, 0, ZclType.UInt16, 4830L);

    public static SimulatedZigbeeDevice DoorSensor() => Make(NodeKind.EndDevice).Named("Acme", "Door", 3).Endpoint(1, 0x0402, [0, 1, 0x0500])
        .Has(1, 1, 0x21, ZclType.UInt8, 200L).Has(1, 0x0500, 0, ZclType.Enum8, 0L, true).Has(1, 0x0500, 1, ZclType.Enum16, 0x0015L, true).Has(1, 0x0500, 2, ZclType.Bitmap16, 0L, true)
        .Has(1, 0x0500, 0x10, ZclType.IeeeAddress, new CL.DeviceProtocols.Protocols.Zigbee.Core.IeeeAddress(0));

    public static SimulatedZigbeeDevice Remote() => Make(NodeKind.EndDevice, 0x117C).Named("IKEA of Sweden", "Remote", 3).Endpoint(1, 0x0820, [0, 1, 3], [3, 4, 5, 6, 8, 0x19]).Has(1, 1, 0x21, ZclType.UInt8, 174L);
}
