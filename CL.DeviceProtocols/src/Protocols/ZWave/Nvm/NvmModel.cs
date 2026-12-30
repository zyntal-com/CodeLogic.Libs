using System.Text.Json.Serialization;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;

namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

/// <summary>The content of a 700/800-series controller NVM, independent of how the pages and files are laid out.</summary>
/// <remarks>Ported from zwave-js <c>NVMJSON</c> (<c>nvmedit/src/convert.ts</c>). The JSON form is the same as the one zwave-js reads and writes.</remarks>
public sealed record NvmModel
{
    /// <summary>Protocol file format (0–5). It follows from the SDK version the NVM is written for.</summary>
    [JsonPropertyName("format")]
    public int Format { get; init; }
    /// <summary>Format byte of the application version file; null when it is 0, as it should be.</summary>
    [JsonPropertyName("applicationFileFormat"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ApplicationFileFormat { get; init; }
    /// <summary>The flash layout; null uses the layout of a 700-series controller.</summary>
    [JsonPropertyName("meta"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Nvm3Meta? Meta { get; init; }
    /// <summary>The controller's own data.</summary>
    [JsonPropertyName("controller")]
    public required NvmController Controller { get; init; }
    /// <summary>Classic nodes by node ID (1–232).</summary>
    [JsonPropertyName("nodes")]
    public IReadOnlyDictionary<int, NvmNode> Nodes { get; init; } = new Dictionary<int, NvmNode>();
    /// <summary>Long Range nodes by node ID (256 and up); null when there are none.</summary>
    [JsonPropertyName("lrNodes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<int, NvmDeviceInfo>? LongRangeNodes { get; init; }
}

/// <summary>How the NVM3 file system of a 700/800-series controller uses its flash.</summary>
/// <remarks>Ported from zwave-js <c>NVM3Meta</c> (<c>nvmedit/src/lib/NVM3.ts</c>).</remarks>
public sealed record Nvm3Meta
{
    /// <summary>800 series: one 40 KiB file system for application and protocol. 700 series: separate ones (12 KiB and 36 KiB).</summary>
    [JsonPropertyName("sharedFileSystem")]
    public bool SharedFileSystem { get; init; }
    /// <summary>Page size in bytes; null uses the largest for the series (2048 or 8192). Larger sizes are reduced to that.</summary>
    [JsonPropertyName("pageSize")]
    public int? PageSize { get; init; }
    /// <summary>Device family field of the page headers.</summary>
    [JsonPropertyName("deviceFamily")]
    public int DeviceFamily { get; init; } = 2047;
    /// <summary>Write size field of the page headers: 0 allows one write per 32-bit word, 1 allows two.</summary>
    [JsonPropertyName("writeSize")]
    public int WriteSize { get; init; } = 1;
    /// <summary>Memory-mapped field of the page headers.</summary>
    [JsonPropertyName("memoryMapped")]
    public bool MemoryMapped { get; init; } = true;
}

/// <summary>The controller's own data in a 700/800-series NVM.</summary>
/// <remarks>Ported from zwave-js <c>NVMJSONController</c>.</remarks>
public sealed record NvmController
{
    /// <summary>Protocol version, e.g. <c>7.19.0</c>. It only changes when the protocol file format does.</summary>
    [JsonPropertyName("protocolVersion")]
    public required string ProtocolVersion { get; init; }
    /// <summary>Application version, normally the SDK version of the firmware.</summary>
    [JsonPropertyName("applicationVersion")]
    public required string ApplicationVersion { get; init; }
    /// <summary>Home ID of the network.</summary>
    [JsonPropertyName("homeId"), JsonConverter(typeof(NvmHomeIdConverter))]
    public required uint HomeId { get; init; }
    /// <summary>The controller's own node ID.</summary>
    [JsonPropertyName("nodeId")]
    public ushort NodeId { get; init; }
    /// <summary>Last node ID that was assigned.</summary>
    [JsonPropertyName("lastNodeId")]
    public byte LastNodeId { get; init; }
    /// <summary>Node ID of the SUC/SIS.</summary>
    [JsonPropertyName("staticControllerNodeId")]
    public ushort StaticControllerNodeId { get; init; }
    /// <summary>Index of the last SUC update entry.</summary>
    [JsonPropertyName("sucLastIndex")]
    public byte SucLastIndex { get; init; }
    /// <summary>Role flags: 0x01 secondary, 0x02 on another network, 0x04 SIS present, 0x08 was the real primary, 0x10 SUC, 0x20 no nodes included.</summary>
    [JsonPropertyName("controllerConfiguration")]
    public byte ControllerConfiguration { get; init; }
    /// <summary>The network changes the SUC remembers.</summary>
    [JsonPropertyName("sucUpdateEntries")]
    public IReadOnlyList<NvmSucUpdateEntry> SucUpdateEntries { get; init; } = [];
    /// <summary>Only in the old form of the controller information (before Long Range).</summary>
    [JsonPropertyName("sucAwarenessPushNeeded")]
    public byte? SucAwarenessPushNeeded { get; init; }
    /// <summary>Highest classic node ID in use.</summary>
    [JsonPropertyName("maxNodeId")]
    public byte MaxNodeId { get; init; }
    /// <summary>Reserved classic node ID.</summary>
    [JsonPropertyName("reservedId")]
    public byte ReservedId { get; init; }
    /// <summary>System state byte.</summary>
    [JsonPropertyName("systemState")]
    public byte SystemState { get; init; }
    /// <summary>Last Long Range node ID that was assigned.</summary>
    [JsonPropertyName("lastNodeIdLR")]
    public ushort? LastNodeIdLongRange { get; init; }
    /// <summary>Highest Long Range node ID in use.</summary>
    [JsonPropertyName("maxNodeIdLR")]
    public ushort? MaxNodeIdLongRange { get; init; }
    /// <summary>Reserved Long Range node ID.</summary>
    [JsonPropertyName("reservedIdLR")]
    public ushort? ReservedIdLongRange { get; init; }
    /// <summary>Primary Long Range channel.</summary>
    [JsonPropertyName("primaryLongRangeChannelId")]
    public byte? PrimaryLongRangeChannelId { get; init; }
    /// <summary>DC/DC converter configuration (255 is the default).</summary>
    [JsonPropertyName("dcdcConfig")]
    public byte? DcdcConfig { get; init; }
    /// <summary>Region and power settings; null when the NVM has none.</summary>
    [JsonPropertyName("rfConfig")]
    public NvmRfConfig? RfConfig { get; init; }
    /// <summary>Preferred repeaters; null when not set.</summary>
    [JsonPropertyName("preferredRepeaters")]
    public IReadOnlyList<int>? PreferredRepeaters { get; init; }
    /// <summary>Whether the controller application is always listening.</summary>
    [JsonPropertyName("isListening")]
    public bool IsListening { get; init; }
    /// <summary>Whether the controller application has optional functionality.</summary>
    [JsonPropertyName("optionalFunctionality")]
    public bool OptionalFunctionality { get; init; }
    /// <summary>Generic device class of the controller application.</summary>
    [JsonPropertyName("genericDeviceClass")]
    public byte GenericDeviceClass { get; init; }
    /// <summary>Specific device class of the controller application.</summary>
    [JsonPropertyName("specificDeviceClass")]
    public byte SpecificDeviceClass { get; init; }
    /// <summary>Command classes the controller application lists.</summary>
    [JsonPropertyName("commandClasses")]
    public NvmCommandClasses CommandClasses { get; init; } = new();
    /// <summary>Data the host application stored; null when there is none.</summary>
    [JsonPropertyName("applicationData"), JsonConverter(typeof(NvmHexConverter))]
    public byte[]? ApplicationData { get; init; }
    /// <summary>Application name (800 series); null when there is none.</summary>
    [JsonPropertyName("applicationName")]
    public string? ApplicationName { get; init; }
}

/// <summary>Command classes of the controller application, by how the controller was included.</summary>
public sealed record NvmCommandClasses
{
    /// <summary>Supported when included without security.</summary>
    [JsonPropertyName("includedInsecurely")]
    public IReadOnlyList<CommandClasses> IncludedInsecurely { get; init; } = [];
    /// <summary>Supported without encryption when included securely.</summary>
    [JsonPropertyName("includedSecurelyInsecureCCs")]
    public IReadOnlyList<CommandClasses> IncludedSecurelyInsecure { get; init; } = [];
    /// <summary>Supported with encryption when included securely.</summary>
    [JsonPropertyName("includedSecurelySecureCCs")]
    public IReadOnlyList<CommandClasses> IncludedSecurelySecure { get; init; } = [];
}

/// <summary>Region and power settings of a 700/800-series controller.</summary>
/// <remarks>Ported from zwave-js <c>NVMJSONControllerRFConfig</c>. Newer SDK versions added the nullable values.</remarks>
public sealed record NvmRfConfig
{
    /// <summary>RF region (255 is the default, Europe).</summary>
    [JsonPropertyName("rfRegion")]
    public RFRegion Region { get; init; } = (RFRegion)0xFF;
    /// <summary>Transmit power in dBm.</summary>
    [JsonPropertyName("txPower")]
    public double TxPower { get; init; }
    /// <summary>Measured output power at 0 dBm, in dBm.</summary>
    [JsonPropertyName("measured0dBm")]
    public double Measured0dBm { get; init; }
    /// <summary>Whether the packet trace interface is on (SDK 7.15.3 and newer).</summary>
    [JsonPropertyName("enablePTI")]
    public byte? EnablePti { get; init; }
    /// <summary>Maximum transmit power in dBm (SDK 7.15.3 and newer).</summary>
    [JsonPropertyName("maxTXPower")]
    public double? MaxTxPower { get; init; }
    /// <summary>Node ID width of the Serial API (SDK 7.21 and newer).</summary>
    [JsonPropertyName("nodeIdType")]
    public NodeIdType? NodeIdType { get; init; }
}

/// <summary>What the controller knows about a node's device: protocol info and device class.</summary>
/// <remarks>Ported from zwave-js <c>NVMJSONLRNode</c> / <c>NVM500NodeInfo</c>.</remarks>
public record NvmDeviceInfo
{
    /// <summary>Always listening (mains powered).</summary>
    [JsonPropertyName("isListening")]
    public bool IsListening { get; init; }
    /// <summary>Frequently listening (FLiRS).</summary>
    [JsonPropertyName("isFrequentListening"), JsonConverter(typeof(NvmFrequentListeningConverter))]
    public FrequentListening FrequentListening { get; init; }
    /// <summary>Can route frames for other nodes.</summary>
    [JsonPropertyName("isRouting")]
    public bool IsRouting { get; init; }
    /// <summary>Supported data rates.</summary>
    [JsonPropertyName("supportedDataRates"), JsonConverter(typeof(NvmDataRatesConverter))]
    public DataRates SupportedDataRates { get; init; }
    /// <summary>Protocol version field (3 bits).</summary>
    [JsonPropertyName("protocolVersion")]
    public byte ProtocolVersion { get; init; }
    /// <summary>Has optional functionality.</summary>
    [JsonPropertyName("optionalFunctionality")]
    public bool OptionalFunctionality { get; init; }
    /// <summary>Controller or end node.</summary>
    [JsonPropertyName("nodeType")]
    public NodeType NodeType { get; init; } = NodeType.EndNode;
    /// <summary>Supports security (legacy flag).</summary>
    [JsonPropertyName("supportsSecurity")]
    public bool SupportsSecurity { get; init; }
    /// <summary>Supports beaming.</summary>
    [JsonPropertyName("supportsBeaming")]
    public bool SupportsBeaming { get; init; }
    /// <summary>Generic device class.</summary>
    [JsonPropertyName("genericDeviceClass")]
    public byte GenericDeviceClass { get; init; }
    /// <summary>Specific device class; null when the node has none.</summary>
    [JsonPropertyName("specificDeviceClass")]
    public byte? SpecificDeviceClass { get; init; }
}

/// <summary>A classic node's device, its neighbors and its place in the SUC update list.</summary>
public sealed record NvmNodeInfo : NvmDeviceInfo
{
    /// <summary>Node IDs of the neighbors.</summary>
    [JsonPropertyName("neighbors")]
    public IReadOnlyList<int> Neighbors { get; init; } = [];
    /// <summary>The last SUC update entry the node received (254 and 255 mean none).</summary>
    [JsonPropertyName("sucUpdateIndex")]
    public byte SucUpdateIndex { get; init; }
}

/// <summary>A classic node in the NVM.</summary>
/// <remarks>Ported from zwave-js <c>NVMJSONNodeWithInfo</c> / <c>NVMJSONVirtualNode</c>. In JSON the values of <see cref="Info"/> are not nested.</remarks>
[JsonConverter(typeof(NvmNodeConverter))]
public sealed record NvmNode
{
    /// <summary>Whether this is a virtual node of a bridge controller.</summary>
    public bool IsVirtual { get; init; }
    /// <summary>The node's information; null for virtual nodes the controller has no information about.</summary>
    public NvmNodeInfo? Info { get; init; }
    /// <summary>Whether the application set the route (priority route).</summary>
    public bool AppRouteLock { get; init; }
    /// <summary>Whether the node is a routing end node that has return routes to the SUC.</summary>
    public bool RouteSlaveSuc { get; init; }
    /// <summary>Whether an SUC update is pending for the node.</summary>
    public bool SucPendingUpdate { get; init; }
    /// <summary>Whether a neighbor discovery is pending for the node.</summary>
    public bool PendingDiscovery { get; init; }
    /// <summary>Last working route.</summary>
    public NvmRoute? LastWorkingRoute { get; init; }
    /// <summary>Next to last working route.</summary>
    public NvmRoute? NextToLastWorkingRoute { get; init; }
}

/// <summary>Data rate of a stored route.</summary>
/// <remarks>Ported from zwave-js <c>RouteProtocolDataRate</c>.</remarks>
public enum NvmRouteDataRate : byte
{
    /// <summary>Not specified.</summary>
    Unspecified = 0,
    /// <summary>9.6 kbit/s.</summary>
    Rate9k6 = 1,
    /// <summary>40 kbit/s.</summary>
    Rate40k = 2,
    /// <summary>100 kbit/s.</summary>
    Rate100k = 3,
    /// <summary>Long Range, 100 kbit/s.</summary>
    LongRange100k = 4,
}

/// <summary>A stored route.</summary>
/// <remarks>Ported from zwave-js <c>Route</c> (<c>nvmedit/src/lib/common/routeCache.ts</c>).</remarks>
public sealed record NvmRoute
{
    /// <summary>Whether the last hop is beamed, and how long.</summary>
    [JsonPropertyName("beaming"), JsonConverter(typeof(NvmFrequentListeningConverter))]
    public FrequentListening Beaming { get; init; }
    /// <summary>Data rate.</summary>
    [JsonPropertyName("protocolRate")]
    public NvmRouteDataRate DataRate { get; init; }
    /// <summary>Repeaters, nearest to the controller first: empty for a direct route, null when there is no route.</summary>
    [JsonPropertyName("repeaterNodeIDs"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<int>? Repeaters { get; init; }
}

/// <summary>Both cached routes to a node.</summary>
/// <param name="LastWorking">Last working route.</param>
/// <param name="NextToLastWorking">Next to last working route.</param>
public sealed record NvmRoutes(NvmRoute? LastWorking, NvmRoute? NextToLastWorking);

/// <summary>A network change the SUC remembers for other controllers.</summary>
/// <remarks>Ported from zwave-js <c>SUCUpdateEntry</c> (<c>nvmedit/src/lib/common/sucUpdateEntry.ts</c>).</remarks>
public sealed record NvmSucUpdateEntry
{
    /// <summary>The node that changed.</summary>
    [JsonPropertyName("nodeId")]
    public byte NodeId { get; init; }
    /// <summary>Kind of change.</summary>
    [JsonPropertyName("changeType")]
    public byte ChangeType { get; init; }
    /// <summary>Command classes the node supports.</summary>
    [JsonPropertyName("supportedCCs")]
    public IReadOnlyList<CommandClasses> SupportedCCs { get; init; } = [];
    /// <summary>Command classes the node controls.</summary>
    [JsonPropertyName("controlledCCs")]
    public IReadOnlyList<CommandClasses> ControlledCCs { get; init; } = [];
}

/// <summary>The content of a 500-series controller NVM.</summary>
/// <remarks>Ported from zwave-js <c>NVM500JSON</c> (<c>nvmedit/src/nvm500/NVMParser.ts</c>).</remarks>
public sealed record Nvm500Model
{
    /// <summary>Always 500, so the JSON of both series can be told apart.</summary>
    [JsonPropertyName("format")]
    public int Format => 500;
    /// <summary>Product and library; needed to write an NVM.</summary>
    [JsonPropertyName("meta"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Nvm500Meta? Meta { get; init; }
    /// <summary>The controller's own data.</summary>
    [JsonPropertyName("controller")]
    public required Nvm500Controller Controller { get; init; }
    /// <summary>Nodes by node ID (1–232).</summary>
    [JsonPropertyName("nodes")]
    public IReadOnlyDictionary<int, NvmNode> Nodes { get; init; } = new Dictionary<int, NvmNode>();
}

/// <summary>The Z-Wave library type of a 500-series controller, which decides the NVM layout.</summary>
[JsonConverter(typeof(Nvm500LibraryConverter))]
public enum Nvm500Library
{
    /// <summary>Static controller library.</summary>
    Static,
    /// <summary>Bridge controller library (has virtual nodes).</summary>
    Bridge,
}

/// <summary>Product and library of a 500-series NVM.</summary>
/// <remarks>Ported from zwave-js <c>NVM500Meta</c>.</remarks>
public sealed record Nvm500Meta
{
    /// <summary>Manufacturer ID.</summary>
    [JsonPropertyName("manufacturerID")]
    public ushort ManufacturerId { get; init; }
    /// <summary>Firmware ID.</summary>
    [JsonPropertyName("firmwareID")]
    public ushort FirmwareId { get; init; }
    /// <summary>Product type.</summary>
    [JsonPropertyName("productType")]
    public ushort ProductType { get; init; }
    /// <summary>Product ID.</summary>
    [JsonPropertyName("productID")]
    public ushort ProductId { get; init; }
    /// <summary>Library type.</summary>
    [JsonPropertyName("library")]
    public Nvm500Library Library { get; init; }
}

/// <summary>The controller's own data in a 500-series NVM.</summary>
/// <remarks>Ported from zwave-js <c>NVM500JSONController</c>.</remarks>
public sealed record Nvm500Controller
{
    /// <summary>Protocol version, e.g. <c>6.07</c> (SDK 6.82).</summary>
    [JsonPropertyName("protocolVersion")]
    public required string ProtocolVersion { get; init; }
    /// <summary>Firmware version, e.g. <c>1.2</c>.</summary>
    [JsonPropertyName("applicationVersion")]
    public required string ApplicationVersion { get; init; }
    /// <summary>The home ID the controller was made with (or got at its last reset).</summary>
    [JsonPropertyName("ownHomeId"), JsonConverter(typeof(NvmHomeIdConverter))]
    public required uint OwnHomeId { get; init; }
    /// <summary>The home ID of the network the controller joined; null when it did not join one.</summary>
    [JsonPropertyName("learnedHomeId"), JsonConverter(typeof(NvmHomeIdConverter))]
    public uint? LearnedHomeId { get; init; }
    /// <summary>The controller's own node ID; 0 when it started the network itself.</summary>
    [JsonPropertyName("nodeId")]
    public byte NodeId { get; init; }
    /// <summary>Last node ID that was assigned.</summary>
    [JsonPropertyName("lastNodeId")]
    public byte LastNodeId { get; init; }
    /// <summary>Node ID of the SUC/SIS.</summary>
    [JsonPropertyName("staticControllerNodeId")]
    public byte StaticControllerNodeId { get; init; }
    /// <summary>Index of the last SUC update entry.</summary>
    [JsonPropertyName("sucLastIndex")]
    public byte SucLastIndex { get; init; }
    /// <summary>Role flags, see <see cref="NvmController.ControllerConfiguration"/>; 255 on controllers that do not set them.</summary>
    [JsonPropertyName("controllerConfiguration")]
    public byte ControllerConfiguration { get; init; }
    /// <summary>The network changes the SUC remembers.</summary>
    [JsonPropertyName("sucUpdateEntries")]
    public IReadOnlyList<NvmSucUpdateEntry> SucUpdateEntries { get; init; } = [];
    /// <summary>Highest node ID in use.</summary>
    [JsonPropertyName("maxNodeId")]
    public byte MaxNodeId { get; init; }
    /// <summary>Reserved node ID.</summary>
    [JsonPropertyName("reservedId")]
    public byte ReservedId { get; init; }
    /// <summary>System state byte; null when the layout has none (before SDK 6.8x).</summary>
    [JsonPropertyName("systemState")]
    public byte? SystemState { get; init; }
    /// <summary>Whether the watchdog was started.</summary>
    [JsonPropertyName("watchdogStarted")]
    public byte WatchdogStarted { get; init; }
    /// <summary>Power settings.</summary>
    [JsonPropertyName("rfConfig")]
    public Nvm500RfConfig RfConfig { get; init; } = new();
    /// <summary>Preferred repeaters.</summary>
    [JsonPropertyName("preferredRepeaters")]
    public IReadOnlyList<int> PreferredRepeaters { get; init; } = [];
    /// <summary>Command classes the controller application lists (without security).</summary>
    [JsonPropertyName("commandClasses")]
    public IReadOnlyList<CommandClasses> CommandClasses { get; init; } = [];
    /// <summary>Data the host application stored; null when there is none.</summary>
    [JsonPropertyName("applicationData"), JsonConverter(typeof(NvmHexConverter))]
    public byte[]? ApplicationData { get; init; }
}

/// <summary>Power settings of a 500-series controller; null for values the NVM layout does not have.</summary>
/// <remarks>Ported from zwave-js <c>NVM500JSONControllerRFConfig</c>.</remarks>
public sealed record Nvm500RfConfig
{
    /// <summary>Normal power level per channel (3 values, 255 is the default).</summary>
    [JsonPropertyName("powerLevelNormal"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<int>? PowerLevelNormal { get; init; }
    /// <summary>Low power level per channel (3 values, 255 is the default).</summary>
    [JsonPropertyName("powerLevelLow"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<int>? PowerLevelLow { get; init; }
    /// <summary>Power mode.</summary>
    [JsonPropertyName("powerMode")]
    public byte? PowerMode { get; init; }
    /// <summary>Whether an external interrupt wakes the controller.</summary>
    [JsonPropertyName("powerModeExtintEnable")]
    public byte? PowerModeExtintEnable { get; init; }
    /// <summary>Wake-up timer timeout.</summary>
    [JsonPropertyName("powerModeWutTimeout")]
    public uint? PowerModeWutTimeout { get; init; }
}
