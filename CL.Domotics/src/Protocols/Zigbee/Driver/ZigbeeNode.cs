using System.Collections.Concurrent;
using CL.Domotics.Protocols.Zigbee.Core;
using CL.Domotics.Protocols.Zigbee.Zcl;
using CL.Domotics.Protocols.Zigbee.Zdo;

namespace CL.Domotics.Protocols.Zigbee.Driver;

/// <summary>What a value of a device is: an attribute of a cluster, or a data point of Tuya (<see cref="Tuya"/>).</summary>
/// <param name="Endpoint">The endpoint.</param>
/// <param name="Cluster">The cluster.</param>
/// <param name="Id">The number of the attribute.</param>
/// <param name="Manufacturer">The number of the manufacturer whose own attribute it is; 0 for one of the standard.</param>
public readonly record struct ValueKey(byte Endpoint, ushort Cluster, ushort Id, ushort Manufacturer = 0)
{
    /// <summary>The cluster in which Tuya sends its data points.</summary>
    public const ushort TuyaCluster = 0xEF00;

    /// <summary>
    /// The key of an attribute. In a cluster of the manufacturer itself the number of the manufacturer says nothing new, and not every device sends it: it is left out there.
    /// </summary>
    public static ValueKey Of(byte endpoint, ushort cluster, ushort id, ushort? manufacturer) => new(endpoint, cluster, id, cluster < 0xFC00 ? manufacturer ?? 0 : (ushort)0);

    /// <summary>A data point of a Tuya device.</summary>
    /// <param name="datapoint">Its number.</param>
    /// <param name="endpoint">The endpoint.</param>
    public static ValueKey Tuya(byte datapoint, byte endpoint = 1) => new(endpoint, TuyaCluster, datapoint);

    /// <inheritdoc/>
    public override string ToString() => $"{Endpoint}/{ZclClusters.Get(Cluster).Name}/{(Cluster == TuyaCluster ? $"{Id}" : ZclClusters.Get(Cluster).Attribute(Id, Manufacturer == 0 ? null : Manufacturer)?.Name ?? $"0x{Id:X4}")}";
}

/// <summary>A value as it was last reported, read or set.</summary>
/// <param name="Value">The value (see <see cref="ZclCodec"/>), or null for "not known".</param>
/// <param name="At">When.</param>
public sealed record ZigbeeValue(object? Value, DateTimeOffset At);

/// <summary>An endpoint of a device.</summary>
/// <param name="Id">Its number, 1 to 240.</param>
public sealed record ZigbeeEndpoint(byte Id)
{
    /// <summary>Its profile, or 0 when it was not read.</summary>
    public ushort ProfileId { get; init; }

    /// <summary>What kind of device it is, by its profile.</summary>
    public ushort DeviceId { get; init; }

    /// <summary>The clusters that it has.</summary>
    public IReadOnlyList<ushort> Inputs { get; init; } = [];

    /// <summary>The clusters that it uses on others.</summary>
    public IReadOnlyList<ushort> Outputs { get; init; } = [];
}

/// <summary>What a device tells about its product (cluster Basic).</summary>
public sealed record ZigbeeProduct
{
    /// <summary>The name of its manufacturer, as it has it.</summary>
    public string? Manufacturer { get; init; }

    /// <summary>The name of its model, as it has it.</summary>
    public string? Model { get; init; }

    /// <summary>What it runs on: 1 and 2 the mains, 3 a battery, 4 direct current, 5 and 6 the mains with a backup.</summary>
    public byte? PowerSource { get; init; }

    /// <summary>The version of its application.</summary>
    public byte? ApplicationVersion { get; init; }

    /// <summary>The version of its Zigbee stack.</summary>
    public byte? StackVersion { get; init; }

    /// <summary>The version of its hardware.</summary>
    public byte? HardwareVersion { get; init; }

    /// <summary>The version of the cluster library.</summary>
    public byte? ZclVersion { get; init; }

    /// <summary>When it was made, as it has it.</summary>
    public string? DateCode { get; init; }

    /// <summary>Its firmware, as it has it.</summary>
    public string? SoftwareBuild { get; init; }
}

/// <summary>A device in the network, as the driver knows it.</summary>
/// <param name="address">Its address.</param>
/// <param name="networkAddress">Its short address.</param>
public sealed class ZigbeeNode(IeeeAddress address, ushort networkAddress)
{
    private readonly ConcurrentDictionary<ValueKey, ZigbeeValue> _values = new();
    private volatile IReadOnlyList<ZigbeeEndpoint> _endpoints = [];

    /// <summary>Its address, which never changes.</summary>
    public IeeeAddress Address { get; } = address;

    /// <summary>Its short address. It can change when it loses its parent.</summary>
    public ushort NetworkAddress { get; internal set; } = networkAddress;

    /// <summary>What it is in the network.</summary>
    public NodeKind Kind { get; internal set; } = NodeKind.Unknown;

    /// <summary>The number of its manufacturer, or 0 when it is not known.</summary>
    public ushort ManufacturerCode { get; internal set; }

    /// <summary>Whether its radio is always on, or null when that is not known.</summary>
    public bool? ListensAlways { get; internal set; }

    /// <summary>What it tells about its product.</summary>
    public ZigbeeProduct Product { get; internal set; } = new();

    /// <summary>Its endpoints, the lowest first.</summary>
    public IReadOnlyList<ZigbeeEndpoint> Endpoints { get => _endpoints; internal set => _endpoints = [.. value.OrderBy(e => e.Id)]; }

    /// <summary>Whether it was read completely.</summary>
    public bool IsReady { get; internal set; }

    /// <summary>For which class, and which version of it, it was set up: reports and bindings. Null when it was not.</summary>
    public string? ConfiguredFor { get; internal set; }

    /// <summary>How far reading it is, or null when it was not read in this run.</summary>
    public DeviceReading? Reading { get; internal set; }

    /// <summary>When it was last heard, or null when that was not in this run.</summary>
    public DateTimeOffset? LastSeen { get; internal set; }

    /// <summary>Whether it answers.</summary>
    public bool IsOnline { get; internal set; } = true;

    /// <summary>How well the last message of it was heard, 0 to 255; null before the first one. When another device passed it on, that one was heard.</summary>
    public byte? LinkQuality { get; internal set; }

    /// <summary>The strength of the signal of its last message in dBm, or null.</summary>
    public int? Signal { get; internal set; }

    /// <summary>Whether it sleeps most of the time. What is not known yet does not count as sleeping.</summary>
    public bool IsSleeping => Kind == NodeKind.EndDevice && ListensAlways != true;

    private TaskCompletionSource _heard = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Is done as soon as something is heard of it.</summary>
    internal Task NextHeard => Volatile.Read(ref _heard).Task;

    internal void WakeUp() => Interlocked.Exchange(ref _heard, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    // Whether its clock counts from 1970 and not from 2000. Only some devices of Tuya do.
    internal bool TuyaTimeFrom1970 { get; set; }

    // The button that is held down, for devices that do not say which one was let go.
    internal int? HeldButton { get; set; }

    // Everything is asked again, also what is known already.
    internal bool ReadAgain { get; set; }

    // Before that it is not asked whether it is there.
    internal DateTimeOffset NextCheck { get; set; }

    // The last command, to know one that comes twice.
    internal (byte Sequence, byte Endpoint, ushort Cluster, byte Command, DateTimeOffset At)? LastCommand { get; set; }

    // Cancelled when it left the network.
    internal CancellationTokenSource Gone { get; } = new();

    // The last frame that was answered, so that one that comes twice is not.
    internal (byte Sequence, DateTimeOffset At)? LastAnswered { get; set; }

    // How often in a row it was not reached.
    internal int Failures { get; set; }

    // Set while it is known to listen: it just sent something, or was told to stay awake.
    internal DateTimeOffset AwakeUntil { get; set; }

    /// <summary>The clusters that its manufacturer has in another way.</summary>
    internal IReadOnlyDictionary<ushort, ZclCluster> OwnClusters { get; set; } = new Dictionary<ushort, ZclCluster>();

    /// <summary>A cluster as this device has it.</summary>
    /// <param name="id">Its number.</param>
    public ZclCluster Cluster(ushort id) => OwnClusters.GetValueOrDefault(id) ?? ZclClusters.Get(id);

    /// <summary>All values that are known.</summary>
    public IReadOnlyDictionary<ValueKey, ZigbeeValue> Values => _values;

    /// <summary>A value, or null when it is not known.</summary>
    public ZigbeeValue? Value(ValueKey key) => _values.GetValueOrDefault(key);

    /// <summary>The first endpoint that has a cluster, or null.</summary>
    /// <param name="cluster">The cluster.</param>
    public ZigbeeEndpoint? EndpointWith(ushort cluster) => _endpoints.FirstOrDefault(e => e.Inputs.Contains(cluster));

    /// <summary>An endpoint by its number, or null.</summary>
    public ZigbeeEndpoint? Endpoint(byte id) => _endpoints.FirstOrDefault(e => e.Id == id);

    internal void Store(ValueKey key, ZigbeeValue value) => _values[key] = value;

    internal void Forget() => _values.Clear();

    /// <inheritdoc/>
    public override string ToString() => $"{Address} (0x{NetworkAddress:X4})";
}
