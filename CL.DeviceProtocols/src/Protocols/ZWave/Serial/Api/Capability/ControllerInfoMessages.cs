using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;

// Ported from zwave-js serial/src/serialapi/capability/* and memory/GetControllerIdMessages.ts.
// All of these only ask the controller about itself: nothing goes over the air and nothing changes.

/// <summary>Z-Wave library type of the controller firmware.</summary>
public enum ZWaveLibraryType : byte
{
    /// <summary>Unknown.</summary>
    Unknown = 0,
    /// <summary>Static controller.</summary>
    StaticController = 1,
    /// <summary>(Portable) controller.</summary>
    Controller = 2,
    /// <summary>Enhanced end node.</summary>
    EnhancedSlave = 3,
    /// <summary>End node.</summary>
    Slave = 4,
    /// <summary>Installer controller.</summary>
    Installer = 5,
    /// <summary>Routing end node.</summary>
    RoutingSlave = 6,
    /// <summary>Bridge controller.</summary>
    BridgeController = 7,
    /// <summary>Device under test.</summary>
    DeviceUnderTest = 8,
    /// <summary>Not applicable.</summary>
    NotApplicable = 9,
    /// <summary>AV remote.</summary>
    AvRemote = 10,
    /// <summary>AV device.</summary>
    AvDevice = 11,
}

/// <summary>Base for controller queries: Controller priority, response expected, empty request payload.</summary>
/// <typeparam name="TResponse">The response type.</typeparam>
public abstract class ControllerQuery<TResponse> : SerialApiRequest<TResponse> where TResponse : class, ISerialApiMessage
{
    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) { }

    /// <inheritdoc/>
    public sealed override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) => Parse(message, context);

    /// <summary>Parses the response.</summary>
    protected abstract TResponse Parse(SerialMessage message, SerialApiContext context);
}

// ── GetControllerVersion (0x15) ────────────────────────────────────────────────

/// <summary>Asks for the library version string and type.</summary>
public sealed class GetControllerVersionRequest : ControllerQuery<GetControllerVersionResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetControllerVersion;

    /// <inheritdoc/>
    protected override GetControllerVersionResponse Parse(SerialMessage message, SerialApiContext context)
    {
        var payload = message.Payload.Span;
        var nul = payload.IndexOf((byte)0);
        if (nul < 0 || nul + 1 >= payload.Length) throw new PayloadTooShortException(nul + 2, payload.Length);
        return new GetControllerVersionResponse(message, Encoding.ASCII.GetString(payload[..nul]), (ZWaveLibraryType)payload[nul + 1]);
    }
}

/// <summary>Library version string (e.g. "Z-Wave 6.09") and library type.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="LibraryVersion">The version string.</param>
/// <param name="LibraryType">The library type.</param>
public sealed record GetControllerVersionResponse(SerialMessage Raw, string LibraryVersion, ZWaveLibraryType LibraryType) : ISerialApiMessage;

// ── GetControllerId (0x20) ─────────────────────────────────────────────────────

/// <summary>Asks for the home ID and the controller's own node ID.</summary>
public sealed class GetControllerIdRequest : ControllerQuery<GetControllerIdResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetControllerId;

    /// <inheritdoc/>
    protected override GetControllerIdResponse Parse(SerialMessage message, SerialApiContext context)
    {
        var reader = new PayloadReader(message.Payload.Span);
        var homeId = reader.ReadUInt32();
        // Node ID width depends on the node ID type the controller currently uses.
        return new GetControllerIdResponse(message, homeId, reader.ReadNodeId(context.NodeIdType));
    }
}

/// <summary>Home ID and own node ID.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="HomeId">The network's home ID.</param>
/// <param name="OwnNodeId">The controller's node ID.</param>
public sealed record GetControllerIdResponse(SerialMessage Raw, uint HomeId, ushort OwnNodeId) : ISerialApiMessage;

// ── GetSerialApiCapabilities (0x07) ────────────────────────────────────────────

/// <summary>Asks for the firmware version, manufacturer IDs and the supported function IDs.</summary>
public sealed class GetSerialApiCapabilitiesRequest : ControllerQuery<GetSerialApiCapabilitiesResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetSerialApiCapabilities;

    /// <inheritdoc/>
    protected override GetSerialApiCapabilitiesResponse Parse(SerialMessage message, SerialApiContext context)
    {
        var reader = new PayloadReader(message.Payload.Span);
        var major = reader.ReadByte();
        var minor = reader.ReadByte();
        var manufacturerId = reader.ReadUInt16();
        var productType = reader.ReadUInt16();
        var productId = reader.ReadUInt16();
        var functions = BitMask.Parse(reader.ReadBytes(32)).Select(f => (FunctionType)f).ToHashSet();
        return new GetSerialApiCapabilitiesResponse(message, $"{major}.{minor}", manufacturerId, productType, productId, functions);
    }
}

/// <summary>Firmware version, manufacturer IDs and supported functions.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="FirmwareVersion">Serial API application version, "major.minor".</param>
/// <param name="ManufacturerId">Manufacturer ID.</param>
/// <param name="ProductType">Product type.</param>
/// <param name="ProductId">Product ID.</param>
/// <param name="SupportedFunctions">Function IDs the firmware implements.</param>
public sealed record GetSerialApiCapabilitiesResponse(SerialMessage Raw, string FirmwareVersion, ushort ManufacturerId, ushort ProductType,
    ushort ProductId, IReadOnlySet<FunctionType> SupportedFunctions) : ISerialApiMessage;

// ── GetControllerCapabilities (0x05) ───────────────────────────────────────────

/// <summary>Asks for the controller's role flags.</summary>
public sealed class GetControllerCapabilitiesRequest : ControllerQuery<GetControllerCapabilitiesResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetControllerCapabilities;

    /// <inheritdoc/>
    protected override GetControllerCapabilitiesResponse Parse(SerialMessage message, SerialApiContext context)
    {
        var flags = new PayloadReader(message.Payload.Span).ReadByte();
        return new GetControllerCapabilitiesResponse(message,
            IsSecondary: (flags & 0x01) != 0,
            IsUsingHomeIdFromOtherNetwork: (flags & 0x02) != 0,
            IsSisPresent: (flags & 0x04) != 0,
            WasRealPrimary: (flags & 0x08) != 0,
            IsStaticUpdateController: (flags & 0x10) != 0,
            NoNodesIncluded: (flags & 0x20) != 0);
    }
}

/// <summary>Role flags of the controller.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="IsSecondary">A secondary controller.</param>
/// <param name="IsUsingHomeIdFromOtherNetwork">Joined another network.</param>
/// <param name="IsSisPresent">The network has an SIS.</param>
/// <param name="WasRealPrimary">Was the original primary controller.</param>
/// <param name="IsStaticUpdateController">Is the SUC.</param>
/// <param name="NoNodesIncluded">No nodes in the network yet.</param>
public sealed record GetControllerCapabilitiesResponse(SerialMessage Raw, bool IsSecondary, bool IsUsingHomeIdFromOtherNetwork,
    bool IsSisPresent, bool WasRealPrimary, bool IsStaticUpdateController, bool NoNodesIncluded) : ISerialApiMessage;

// ── GetProtocolVersion (0x09) ──────────────────────────────────────────────────

/// <summary>Asks for the protocol version (SDK 7+, and some 500-series firmware).</summary>
public sealed class GetProtocolVersionRequest : ControllerQuery<GetProtocolVersionResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetProtocolVersion;

    /// <inheritdoc/>
    protected override GetProtocolVersionResponse Parse(SerialMessage message, SerialApiContext context)
    {
        var reader = new PayloadReader(message.Payload.Span);
        var type = reader.ReadByte();
        var version = $"{reader.ReadByte()}.{reader.ReadByte()}.{reader.ReadByte()}";
        ushort? build = null;
        string? hash = null;
        if (reader.Remaining >= 2)
        {
            var b = reader.ReadUInt16();
            if (b != 0) build = b;
        }
        if (reader.Remaining >= 16)
        {
            var h = reader.ReadBytes(16);
            if (h.ContainsAnyExcept((byte)0)) hash = Convert.ToHexStringLower(h);
        }
        return new GetProtocolVersionResponse(message, type, version, build, hash);
    }
}

/// <summary>Protocol type and version.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="ProtocolType">0 Z-Wave, 1 Z-Wave AV, 2 Z-Wave for IP.</param>
/// <param name="ProtocolVersion">"major.minor.patch".</param>
/// <param name="ApplicationFrameworkBuild">Build number, when reported.</param>
/// <param name="GitCommitHash">Commit hash, when reported.</param>
public sealed record GetProtocolVersionResponse(SerialMessage Raw, byte ProtocolType, string ProtocolVersion,
    ushort? ApplicationFrameworkBuild, string? GitCommitHash) : ISerialApiMessage;

// ── GetSerialApiInitData (0x02) ────────────────────────────────────────────────

/// <summary>Asks for the classic node list and API capabilities.</summary>
public sealed class GetSerialApiInitDataRequest : ControllerQuery<GetSerialApiInitDataResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetSerialApiInitData;

    /// <inheritdoc/>
    protected override GetSerialApiInitDataResponse Parse(SerialMessage message, SerialApiContext context)
    {
        var payload = message.Payload.Span;
        var reader = new PayloadReader(payload);
        var apiVersion = reader.ReadByte();
        var caps = reader.ReadByte();
        IReadOnlyList<ushort> nodes = [];
        if (reader.HasMore)
        {
            var length = reader.ReadByte();
            // Controllers must report 29 bytes; anything else is ignored, as zwave-js does.
            if (length == NodeIds.NodeMaskBytes && reader.Remaining >= length)
                nodes = [.. BitMask.Parse(reader.ReadBytes(length)).Select(n => (ushort)n)];
            else
                reader.ReadBytes(Math.Min(length, reader.Remaining));
        }
        byte? chipType = null, chipVersion = null;
        if (reader.Remaining >= 2)
        {
            chipType = reader.ReadByte();
            chipVersion = reader.ReadByte();
        }
        // The official Host API spec swapped some flag meanings by mistake; firmware uses the old encoding.
        return new GetSerialApiInitDataResponse(message,
            ApiVersion: apiVersion < 10 ? apiVersion : apiVersion - 9,
            IsOfficialApiVersion: apiVersion >= 10,
            NodeType: (caps & 0x01) != 0 ? NodeType.EndNode : NodeType.Controller,
            SupportsTimers: (caps & 0x02) != 0,
            IsPrimary: (caps & 0x04) == 0,
            IsSis: (caps & 0x08) != 0,
            NodeIds: nodes,
            ChipType: chipType,
            ChipVersion: chipVersion);
    }
}

/// <summary>Node list and API capabilities.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="ApiVersion">API version (legacy numbering below 10, official numbering minus 9 otherwise).</param>
/// <param name="IsOfficialApiVersion">Whether the official Host API numbering is used.</param>
/// <param name="NodeType">Controller or end node.</param>
/// <param name="SupportsTimers">Timer functions supported.</param>
/// <param name="IsPrimary">The primary controller.</param>
/// <param name="IsSis">The SIS.</param>
/// <param name="NodeIds">Classic node IDs in the network (the controller included).</param>
/// <param name="ChipType">Chip type (5 = 500 series, 7 = 700, 8 = 800), when reported.</param>
/// <param name="ChipVersion">Chip version, when reported.</param>
public sealed record GetSerialApiInitDataResponse(SerialMessage Raw, int ApiVersion, bool IsOfficialApiVersion, NodeType NodeType,
    bool SupportsTimers, bool IsPrimary, bool IsSis, IReadOnlyList<ushort> NodeIds, byte? ChipType, byte? ChipVersion) : ISerialApiMessage
{
    /// <summary>A readable chip name (zwave-js <c>getZWaveChipType</c>), or null when not reported.</summary>
    public string? ChipName => (ChipType, ChipVersion) switch
    {
        (null, _) or (_, null) => null,
        (0x01, 0x02) => "ZW0102",
        (0x02, 0x01) => "ZW0201",
        (0x03, 0x01) => "ZW0301",
        (0x04, 0x01) => "ZM0401 / ZM4102 / SD3402",
        (0x05, 0x00) => "ZW050x",
        (0x07, 0x00) => "EFR32ZG14 / ZGM130S",
        (0x08, 0x00) => "EFR32ZG23 / ZGM230S",
        var (t, v) => $"unknown (type {t}, version {v})",
    };
}

// ── GetSucNodeId (0x56) ────────────────────────────────────────────────────────

/// <summary>Asks which node is the SUC (0 = none).</summary>
public sealed class GetSucNodeIdRequest : ControllerQuery<GetSucNodeIdResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetSucNodeId;

    /// <inheritdoc/>
    protected override GetSucNodeIdResponse Parse(SerialMessage message, SerialApiContext context) =>
        new(message, new PayloadReader(message.Payload.Span).ReadNodeId(context.NodeIdType));
}

/// <summary>The SUC node ID.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="SucNodeId">SUC node ID, 0 when there is none.</param>
public sealed record GetSucNodeIdResponse(SerialMessage Raw, ushort SucNodeId) : ISerialApiMessage;

// ── GetLongRangeNodes (0xDA) ───────────────────────────────────────────────────

/// <summary>Asks for one 128-node segment of the Long Range node list.</summary>
/// <param name="segment">Segment number; node IDs start at 256 + 128 × segment.</param>
public sealed class GetLongRangeNodesRequest(byte segment) : ControllerQuery<GetLongRangeNodesResponse>
{
    /// <summary>The requested segment.</summary>
    public byte Segment => segment;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetLongRangeNodes;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.Byte(segment);

    /// <inheritdoc/>
    protected override GetLongRangeNodesResponse Parse(SerialMessage message, SerialApiContext context)
    {
        var reader = new PayloadReader(message.Payload.Span);
        var more = reader.ReadByte() != 0;
        var seg = reader.ReadByte();
        var length = reader.ReadByte();
        IReadOnlyList<ushort> nodes = [];
        if (reader.Remaining >= length)
        {
            var first = 256 + NodeIds.LongRangeNodesPerSegment * seg;
            // The controller may set bits past the valid range.
            nodes = [.. BitMask.Parse(reader.ReadBytes(length), first).Where(n => n <= NodeIds.MaxLongRange).Select(n => (ushort)n)];
        }
        return new GetLongRangeNodesResponse(message, more, seg, nodes);
    }
}

/// <summary>One segment of the Long Range node list.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="MoreNodes">More segments follow.</param>
/// <param name="Segment">The segment number.</param>
/// <param name="NodeIds">Long Range node IDs in this segment.</param>
public sealed record GetLongRangeNodesResponse(SerialMessage Raw, bool MoreNodes, byte Segment, IReadOnlyList<ushort> NodeIds) : ISerialApiMessage;

// ── GetLongRangeChannel (0xDB) ─────────────────────────────────────────────────

/// <summary>Long Range channel.</summary>
public enum LongRangeChannel : byte
{
    /// <summary>Long Range not supported in the current region.</summary>
    Unsupported = 0x00,
    /// <summary>Channel A.</summary>
    A = 0x01,
    /// <summary>Channel B.</summary>
    B = 0x02,
    /// <summary>Chosen automatically.</summary>
    Auto = 0xFF,
}

/// <summary>Asks for the Long Range channel.</summary>
public sealed class GetLongRangeChannelRequest : ControllerQuery<GetLongRangeChannelResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.GetLongRangeChannel;

    /// <inheritdoc/>
    protected override GetLongRangeChannelResponse Parse(SerialMessage message, SerialApiContext context)
    {
        var reader = new PayloadReader(message.Payload.Span);
        var channel = (LongRangeChannel)reader.ReadByte();
        var flags = reader.TryReadByte();
        return new GetLongRangeChannelResponse(message, channel,
            flags is { } f && (f & 0x10) != 0, flags is { } g && (g & 0x20) != 0);
    }
}

/// <summary>Long Range channel and automatic selection state.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Channel">Current channel.</param>
/// <param name="SupportsAutoChannelSelection">Automatic selection supported.</param>
/// <param name="AutoChannelSelectionActive">Automatic selection active.</param>
public sealed record GetLongRangeChannelResponse(SerialMessage Raw, LongRangeChannel Channel, bool SupportsAutoChannelSelection,
    bool AutoChannelSelectionActive) : ISerialApiMessage;

/// <summary>Sets the Long Range channel.</summary>
/// <remarks>Ported from zwave-js <c>SetLongRangeChannelRequest</c>.</remarks>
/// <param name="channel">The channel; <see cref="LongRangeChannel.Auto"/> only when the controller supports it.</param>
public sealed class SetLongRangeChannelRequest(LongRangeChannel channel) : SerialApiRequest<SetLongRangeChannelResponse>
{
    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SetLongRangeChannel;

    /// <inheritdoc/>
    public override MessagePriority Priority => MessagePriority.Controller;

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context) => writer.Byte((byte)channel);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new SetLongRangeChannelResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);
}

/// <summary>Whether the Long Range channel was set.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Success">Whether it worked.</param>
public sealed record SetLongRangeChannelResponse(SerialMessage Raw, bool Success) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => Success;
}
