using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;

namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

// What a property stands for.
internal enum NvmPropertyKind
{
    // Both series
    ProtocolVersion, ProtocolFileFormat, ApplicationVersion, ApplicationFileFormat, ApplicationData, PreferredRepeaters, SucUpdateEntries,
    AppRouteLock, RouteSlaveSuc, SucPendingUpdate, PendingDiscovery, VirtualNodeIds, NodeIds,
    HomeId, NodeId, LastNodeId, StaticControllerNodeId, SucLastIndex, ControllerConfiguration, MaxNodeId, ReservedId, SystemState,
    NodeInfo, NodeRoutes,
    // 700/800 series
    ApplicationName, LongRangeNodeIds, SucAwarenessPushNeeded, LastNodeIdLongRange, MaxNodeIdLongRange, ReservedIdLongRange,
    PrimaryLongRangeChannelId, DcdcConfig, CommandClassLists, RfConfig, IsListening, OptionalFunctionality, GenericDeviceClass, SpecificDeviceClass,
    LongRangeNodeInfo,
    // 500 series
    LearnedHomeId, CommandClasses, WatchdogStarted, PowerLevelNormal, PowerLevelLow, PowerMode, PowerModeExtintEnable, PowerModeWutTimeout,
}

/// <summary>Names a value in a controller NVM and its type. The known ones are in <see cref="NvmProperties"/>.</summary>
/// <typeparam name="T">The value's type.</typeparam>
public sealed class NvmProperty<T>
{
    internal NvmProperty(NvmPropertyKind kind, int nodeId = 0)
    {
        Kind = kind;
        Node = nodeId;
    }

    internal NvmPropertyKind Kind { get; }
    internal int Node { get; }

    /// <inheritdoc/>
    public override string ToString() => Node == 0 ? Kind.ToString() : $"{Kind} of node {Node}";
}

/// <summary>The values <see cref="NvmEditor"/> can read and change.</summary>
/// <remarks>Ported from zwave-js <c>NVMProperty</c> (<c>nvmedit/src/lib/common/definitions.ts</c>).</remarks>
public static class NvmProperties
{
    /// <summary>Protocol version, e.g. <c>7.19.0</c> or <c>6.07</c>. Cannot be set on the 500 series.</summary>
    public static NvmProperty<string> ProtocolVersion { get; } = new(NvmPropertyKind.ProtocolVersion);
    /// <summary>Protocol file format; 500 for the 500 series, where it cannot be set.</summary>
    public static NvmProperty<int> ProtocolFileFormat { get; } = new(NvmPropertyKind.ProtocolFileFormat);
    /// <summary>Application (firmware) version. Cannot be set on the 500 series.</summary>
    public static NvmProperty<string> ApplicationVersion { get; } = new(NvmPropertyKind.ApplicationVersion);
    /// <summary>Format of the application version file; 500 for the 500 series, where it cannot be set.</summary>
    public static NvmProperty<int> ApplicationFileFormat { get; } = new(NvmPropertyKind.ApplicationFileFormat);
    /// <summary>Data the host application stored.</summary>
    public static NvmProperty<byte[]> ApplicationData { get; } = new(NvmPropertyKind.ApplicationData);
    /// <summary>Application name (700/800 series).</summary>
    public static NvmProperty<string> ApplicationName { get; } = new(NvmPropertyKind.ApplicationName);
    /// <summary>Preferred repeaters.</summary>
    public static NvmProperty<IReadOnlyList<int>> PreferredRepeaters { get; } = new(NvmPropertyKind.PreferredRepeaters);
    /// <summary>The network changes the SUC remembers (at most 64).</summary>
    public static NvmProperty<IReadOnlyList<NvmSucUpdateEntry>> SucUpdateEntries { get; } = new(NvmPropertyKind.SucUpdateEntries);
    /// <summary>Nodes whose route the application set.</summary>
    public static NvmProperty<IReadOnlyList<int>> AppRouteLock { get; } = new(NvmPropertyKind.AppRouteLock);
    /// <summary>Routing end nodes with return routes to the SUC.</summary>
    public static NvmProperty<IReadOnlyList<int>> RouteSlaveSuc { get; } = new(NvmPropertyKind.RouteSlaveSuc);
    /// <summary>Nodes an SUC update is pending for.</summary>
    public static NvmProperty<IReadOnlyList<int>> SucPendingUpdate { get; } = new(NvmPropertyKind.SucPendingUpdate);
    /// <summary>Nodes a neighbor discovery is pending for.</summary>
    public static NvmProperty<IReadOnlyList<int>> PendingDiscovery { get; } = new(NvmPropertyKind.PendingDiscovery);
    /// <summary>Virtual nodes of a bridge controller.</summary>
    public static NvmProperty<IReadOnlyList<int>> VirtualNodeIds { get; } = new(NvmPropertyKind.VirtualNodeIds);
    /// <summary>Classic nodes. On the 500 series they follow from the node information and cannot be set.</summary>
    public static NvmProperty<IReadOnlyList<int>> NodeIds { get; } = new(NvmPropertyKind.NodeIds);
    /// <summary>Long Range nodes (700/800 series).</summary>
    public static NvmProperty<IReadOnlyList<int>> LongRangeNodeIds { get; } = new(NvmPropertyKind.LongRangeNodeIds);

    /// <summary>Home ID (500 series: the controller's own one).</summary>
    public static NvmProperty<uint> HomeId { get; } = new(NvmPropertyKind.HomeId);
    /// <summary>Home ID of the network the controller joined; 0 when it did not (500 series).</summary>
    public static NvmProperty<uint> LearnedHomeId { get; } = new(NvmPropertyKind.LearnedHomeId);
    /// <summary>The controller's own node ID.</summary>
    public static NvmProperty<ushort> NodeId { get; } = new(NvmPropertyKind.NodeId);
    /// <summary>Last node ID that was assigned.</summary>
    public static NvmProperty<byte> LastNodeId { get; } = new(NvmPropertyKind.LastNodeId);
    /// <summary>Node ID of the SUC/SIS.</summary>
    public static NvmProperty<ushort> StaticControllerNodeId { get; } = new(NvmPropertyKind.StaticControllerNodeId);
    /// <summary>Index of the last SUC update entry.</summary>
    public static NvmProperty<byte> SucLastIndex { get; } = new(NvmPropertyKind.SucLastIndex);
    /// <summary>Role flags, see <see cref="NvmController.ControllerConfiguration"/>.</summary>
    public static NvmProperty<byte> ControllerConfiguration { get; } = new(NvmPropertyKind.ControllerConfiguration);
    /// <summary>Highest classic node ID in use.</summary>
    public static NvmProperty<byte> MaxNodeId { get; } = new(NvmPropertyKind.MaxNodeId);
    /// <summary>Reserved classic node ID.</summary>
    public static NvmProperty<byte> ReservedId { get; } = new(NvmPropertyKind.ReservedId);
    /// <summary>System state byte.</summary>
    public static NvmProperty<byte> SystemState { get; } = new(NvmPropertyKind.SystemState);
    /// <summary>Only in the controller information without Long Range (700 series).</summary>
    public static NvmProperty<byte> SucAwarenessPushNeeded { get; } = new(NvmPropertyKind.SucAwarenessPushNeeded);
    /// <summary>Last Long Range node ID that was assigned (700/800 series).</summary>
    public static NvmProperty<ushort> LastNodeIdLongRange { get; } = new(NvmPropertyKind.LastNodeIdLongRange);
    /// <summary>Highest Long Range node ID in use (700/800 series).</summary>
    public static NvmProperty<ushort> MaxNodeIdLongRange { get; } = new(NvmPropertyKind.MaxNodeIdLongRange);
    /// <summary>Reserved Long Range node ID (700/800 series).</summary>
    public static NvmProperty<ushort> ReservedIdLongRange { get; } = new(NvmPropertyKind.ReservedIdLongRange);
    /// <summary>Primary Long Range channel (700/800 series).</summary>
    public static NvmProperty<byte> PrimaryLongRangeChannelId { get; } = new(NvmPropertyKind.PrimaryLongRangeChannelId);
    /// <summary>DC/DC converter configuration (700/800 series).</summary>
    public static NvmProperty<byte> DcdcConfig { get; } = new(NvmPropertyKind.DcdcConfig);

    /// <summary>Command classes the controller application lists (700/800 series).</summary>
    public static NvmProperty<NvmCommandClasses> CommandClassLists { get; } = new(NvmPropertyKind.CommandClassLists);
    /// <summary>Region and power settings (700/800 series).</summary>
    public static NvmProperty<NvmRfConfig> RfConfig { get; } = new(NvmPropertyKind.RfConfig);
    /// <summary>Whether the controller application is always listening (700/800 series).</summary>
    public static NvmProperty<bool> IsListening { get; } = new(NvmPropertyKind.IsListening);
    /// <summary>Whether the controller application has optional functionality (700/800 series).</summary>
    public static NvmProperty<bool> OptionalFunctionality { get; } = new(NvmPropertyKind.OptionalFunctionality);
    /// <summary>Generic device class of the controller application (700/800 series).</summary>
    public static NvmProperty<byte> GenericDeviceClass { get; } = new(NvmPropertyKind.GenericDeviceClass);
    /// <summary>Specific device class of the controller application (700/800 series).</summary>
    public static NvmProperty<byte> SpecificDeviceClass { get; } = new(NvmPropertyKind.SpecificDeviceClass);

    /// <summary>Command classes the controller application lists (500 series).</summary>
    public static NvmProperty<IReadOnlyList<CommandClasses>> CommandClasses { get; } = new(NvmPropertyKind.CommandClasses);
    /// <summary>Whether the watchdog was started (500 series).</summary>
    public static NvmProperty<byte> WatchdogStarted { get; } = new(NvmPropertyKind.WatchdogStarted);
    /// <summary>Normal power level per channel, 3 values (500 series, SDK 6.7x and newer).</summary>
    public static NvmProperty<IReadOnlyList<int>> PowerLevelNormal { get; } = new(NvmPropertyKind.PowerLevelNormal);
    /// <summary>Low power level per channel, 3 values (500 series, SDK 6.7x and newer).</summary>
    public static NvmProperty<IReadOnlyList<int>> PowerLevelLow { get; } = new(NvmPropertyKind.PowerLevelLow);
    /// <summary>Power mode (500 series, SDK 6.8x).</summary>
    public static NvmProperty<byte> PowerMode { get; } = new(NvmPropertyKind.PowerMode);
    /// <summary>Whether an external interrupt wakes the controller (500 series, SDK 6.8x).</summary>
    public static NvmProperty<byte> PowerModeExtintEnable { get; } = new(NvmPropertyKind.PowerModeExtintEnable);
    /// <summary>Wake-up timer timeout (500 series, SDK 6.8x).</summary>
    public static NvmProperty<uint> PowerModeWutTimeout { get; } = new(NvmPropertyKind.PowerModeWutTimeout);

    /// <summary>Information about a classic node.</summary>
    /// <param name="nodeId">Node ID, 1–232.</param>
    public static NvmProperty<NvmNodeInfo> NodeInfo(int nodeId) => new(NvmPropertyKind.NodeInfo, Classic(nodeId));

    /// <summary>The cached routes to a classic node.</summary>
    /// <param name="nodeId">Node ID, 1–232.</param>
    public static NvmProperty<NvmRoutes> NodeRoutes(int nodeId) => new(NvmPropertyKind.NodeRoutes, Classic(nodeId));

    /// <summary>Information about a Long Range node (700/800 series).</summary>
    /// <param name="nodeId">Node ID, 256–4000.</param>
    public static NvmProperty<NvmDeviceInfo> LongRangeNodeInfo(int nodeId) => nodeId is >= Nvm3Files.FirstLongRangeNodeId and <= MaxLongRangeNodeId
        ? new(NvmPropertyKind.LongRangeNodeInfo, nodeId)
        : throw new ArgumentOutOfRangeException(nameof(nodeId), nodeId, "A Long Range node ID is 256 to 4000.");

    internal const int MaxLongRangeNodeId = 4000;

    private static int Classic(int nodeId) => nodeId is >= 1 and <= NvmEntries.MaxNodes
        ? nodeId
        : throw new ArgumentOutOfRangeException(nameof(nodeId), nodeId, "A classic node ID is 1 to 232.");
}

// Reads and changes values of an NVM without knowing how the series stores them.
// Ported from zwave-js NVMAdapter (nvmedit/src/lib/common/definitions.ts).
internal abstract class NvmAdapter
{
    // Null when the value is not there (or the series does not have it).
    public abstract object? GetValue(NvmPropertyKind kind, int node);

    // Null deletes. False when this NVM cannot store the value.
    public abstract bool SetValue(NvmPropertyKind kind, int node, object? value);

    // T is a reference type here or the result is boxed: "missing" is always null.
    public object? Find<T>(NvmProperty<T> property) => GetValue(property.Kind, property.Node);

    public T Get<T>(NvmProperty<T> property) => Find(property) is T value
        ? value
        : throw new NvmException(NvmFault.ObjectNotFound, $"The NVM does not have {property}.");

    public bool Set<T>(NvmProperty<T> property, T value) => SetValue(property.Kind, property.Node, value);
}
