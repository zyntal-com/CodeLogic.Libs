using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;

// Ported from zwave-js serial/src/serialapi/application/*. These arrive from the controller unsolicited.

/// <summary>How a frame was addressed.</summary>
public enum FrameType : byte
{
    /// <summary>To this node only.</summary>
    Singlecast,
    /// <summary>To a group of nodes.</summary>
    Multicast,
    /// <summary>To every node.</summary>
    Broadcast,
}

/// <summary>Receive status of a command frame (the first payload byte).</summary>
/// <param name="RoutedBusy">A response route is locked by the application.</param>
/// <param name="LowPower">Received at low output power.</param>
/// <param name="FrameType">Singlecast, multicast or broadcast.</param>
/// <param name="IsExploreFrame">Received as an explorer frame (broadcast only).</param>
/// <param name="IsForeignFrame">A frame for another node (promiscuous mode).</param>
/// <param name="FromForeignHomeId">From another network (SmartStart inclusion).</param>
public readonly record struct ReceiveStatus(bool RoutedBusy, bool LowPower, FrameType FrameType, bool IsExploreFrame,
    bool IsForeignFrame, bool FromForeignHomeId)
{
    /// <summary>Decodes the status byte.</summary>
    public static ReceiveStatus Parse(byte status)
    {
        var type = (status & 0x0C) switch
        {
            0x08 => FrameType.Multicast,
            0x04 => FrameType.Broadcast,
            _ => FrameType.Singlecast,
        };
        return new ReceiveStatus((status & 0x01) != 0, (status & 0x02) != 0, type,
            type == FrameType.Broadcast && (status & 0x10) != 0, (status & 0x40) != 0, (status & 0x80) != 0);
    }
}

/// <summary>A command class frame received from a node.</summary>
public interface IReceivedCommand : ISerialApiMessage
{
    /// <summary>Receive status.</summary>
    ReceiveStatus Status { get; }

    /// <summary>The sending node.</summary>
    ushort SourceNodeId { get; }

    /// <summary>The command class bytes (CC ID, command, payload).</summary>
    ReadOnlyMemory<byte> CommandBytes { get; }

    /// <summary>RSSI of the frame in dBm, when the controller reports it.</summary>
    sbyte? Rssi { get; }
}

/// <summary>A command from a node: <c>status, source, length, CC bytes</c> (function 0x04).</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Status">Receive status.</param>
/// <param name="SourceNodeId">The sending node.</param>
/// <param name="CommandBytes">The command class bytes.</param>
public sealed record ApplicationCommandRequest(SerialMessage Raw, ReceiveStatus Status, ushort SourceNodeId, ReadOnlyMemory<byte> CommandBytes)
    : IReceivedCommand
{
    /// <inheritdoc/>
    public sbyte? Rssi => null;

    /// <summary>Parses the frame.</summary>
    public static ApplicationCommandRequest Parse(SerialMessage message, SerialApiContext context)
    {
        var reader = new PayloadReader(message.Payload.Span);
        var status = ReceiveStatus.Parse(reader.ReadByte());
        var source = reader.ReadNodeId(context.NodeIdType);
        var length = reader.ReadByte();
        var start = reader.Position;
        reader.ReadBytes(length);
        return new ApplicationCommandRequest(message, status, source, message.Payload.Slice(start, length));
    }
}

/// <summary>
/// A command from a node through the Bridge API (function 0xA8): <c>status, destination, source, length, CC bytes,
/// multicast mask length, mask, RSSI</c>.
/// </summary>
/// <param name="Raw">The frame.</param>
/// <param name="Status">Receive status.</param>
/// <param name="DestinationNodeId">The addressed node (the controller or one of its virtual nodes).</param>
/// <param name="SourceNodeId">The sending node.</param>
/// <param name="CommandBytes">The command class bytes.</param>
/// <param name="MulticastNodeIds">Addressed nodes of a multicast frame.</param>
/// <param name="Rssi">RSSI in dBm, when present.</param>
public sealed record BridgeApplicationCommandRequest(SerialMessage Raw, ReceiveStatus Status, ushort DestinationNodeId, ushort SourceNodeId,
    ReadOnlyMemory<byte> CommandBytes, IReadOnlyList<ushort> MulticastNodeIds, sbyte? Rssi) : IReceivedCommand
{
    /// <summary>Parses the frame. The RSSI byte is missing on some firmware.</summary>
    public static BridgeApplicationCommandRequest Parse(SerialMessage message, SerialApiContext context)
    {
        var reader = new PayloadReader(message.Payload.Span);
        var status = ReceiveStatus.Parse(reader.ReadByte());
        var destination = reader.ReadNodeId(context.NodeIdType);
        var source = reader.ReadNodeId(context.NodeIdType);
        var length = reader.ReadByte();
        var start = reader.Position;
        reader.ReadBytes(length);
        IReadOnlyList<ushort> multicast = [];
        if (reader.HasMore)
        {
            var maskLength = reader.ReadByte();
            var mask = reader.ReadBytes(Math.Min(maskLength, reader.Remaining));
            if (status.FrameType == FrameType.Multicast) multicast = [.. BitMask.Parse(mask).Select(n => (ushort)n)];
        }
        sbyte? rssi = reader.HasMore ? reader.ReadSByte() : null;
        return new BridgeApplicationCommandRequest(message, status, destination, source, message.Payload.Slice(start, length), multicast, rssi);
    }
}

/// <summary>Kinds of <c>ApplicationUpdateRequest</c> (function 0x49).</summary>
public enum ApplicationUpdateType : byte
{
    /// <summary>The SUC node ID changed.</summary>
    SucIdChanged = 0x10,
    /// <summary>Another controller removed a node.</summary>
    NodeRemoved = 0x20,
    /// <summary>Another controller added a node.</summary>
    NodeAdded = 0x40,
    /// <summary>Routing pending.</summary>
    RoutingPending = 0x80,
    /// <summary>A node information request failed.</summary>
    NodeInfoRequestFailed = 0x81,
    /// <summary>A node information request is done.</summary>
    NodeInfoRequestDone = 0x82,
    /// <summary>A node information frame arrived.</summary>
    NodeInfoReceived = 0x84,
    /// <summary>A SmartStart node asks to be included.</summary>
    SmartStartHomeIdReceived = 0x85,
    /// <summary>An included SmartStart node powered up.</summary>
    SmartStartNodeInfoReceived = 0x86,
    /// <summary>A SmartStart Long Range node asks to be included.</summary>
    SmartStartLongRangeHomeIdReceived = 0x87,
}

/// <summary>An update from the controller about the network (function 0x49).</summary>
/// <param name="Raw">The frame.</param>
/// <param name="UpdateType">What happened.</param>
public abstract record ApplicationUpdateRequest(SerialMessage Raw, ApplicationUpdateType UpdateType) : ISerialApiMessage
{
    /// <summary>Parses the frame into the matching subtype; unknown types become <see cref="ApplicationUpdateOther"/>.</summary>
    public static ApplicationUpdateRequest Parse(SerialMessage message, SerialApiContext context)
    {
        var payload = message.Payload.Span;
        if (payload.Length == 0) throw new PayloadTooShortException(1, 0);
        var type = (ApplicationUpdateType)payload[0];
        var rest = payload[1..];
        return type switch
        {
            ApplicationUpdateType.NodeInfoReceived or ApplicationUpdateType.NodeAdded =>
                new ApplicationUpdateNodeInfo(message, type, NodeUpdatePayload.Parse(rest, context.NodeIdType)),
            ApplicationUpdateType.NodeInfoRequestFailed => new ApplicationUpdateNodeInfoRequestFailed(message),
            ApplicationUpdateType.NodeRemoved or ApplicationUpdateType.SucIdChanged =>
                new ApplicationUpdateNodeId(message, type, new PayloadReader(rest).ReadNodeId(context.NodeIdType)),
            ApplicationUpdateType.SmartStartHomeIdReceived or ApplicationUpdateType.SmartStartLongRangeHomeIdReceived =>
                ApplicationUpdateSmartStartHomeId.ParseBody(message, type, rest, context),
            ApplicationUpdateType.SmartStartNodeInfoReceived => ApplicationUpdateSmartStartIncludedNodeInfo.ParseBody(message, rest, context),
            _ => new ApplicationUpdateOther(message, type),
        };
    }
}

/// <summary>A node information frame arrived, or another controller added a node.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="UpdateType"><see cref="ApplicationUpdateType.NodeInfoReceived"/> or <see cref="ApplicationUpdateType.NodeAdded"/>.</param>
/// <param name="Node">The node's information.</param>
public sealed record ApplicationUpdateNodeInfo(SerialMessage Raw, ApplicationUpdateType UpdateType, NodeUpdatePayload Node)
    : ApplicationUpdateRequest(Raw, UpdateType);

/// <summary>A node information request failed.</summary>
/// <param name="Raw">The frame.</param>
public sealed record ApplicationUpdateNodeInfoRequestFailed(SerialMessage Raw)
    : ApplicationUpdateRequest(Raw, ApplicationUpdateType.NodeInfoRequestFailed), ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => false;
}

/// <summary>A node was removed by another controller, or the SUC changed.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="UpdateType"><see cref="ApplicationUpdateType.NodeRemoved"/> or <see cref="ApplicationUpdateType.SucIdChanged"/>.</param>
/// <param name="NodeId">The removed node, or the new SUC.</param>
public sealed record ApplicationUpdateNodeId(SerialMessage Raw, ApplicationUpdateType UpdateType, ushort NodeId)
    : ApplicationUpdateRequest(Raw, UpdateType);

/// <summary>
/// A SmartStart node asks to be included (0x85 classic, 0x87 Long Range): <c>node, RX status, NWI home ID (4), length,
/// basic, generic, specific, CCs</c>. Match <see cref="NwiHomeId"/> against <c>Dsk.NwiHomeId</c> of the provisioning
/// entries, then include with <c>AddNodeDskToNetworkRequest</c>.
/// </summary>
/// <remarks>Ported from zwave-js <c>ApplicationUpdateRequestSmartStartHomeIDReceived</c> and <c>…LongRangeHomeIDReceived</c>.</remarks>
/// <param name="Raw">The frame.</param>
/// <param name="UpdateType">Classic or Long Range.</param>
/// <param name="RemoteNodeId">Node ID field (usually 0).</param>
/// <param name="NwiHomeId">The node's network-wide-inclusion home ID (derived from its DSK).</param>
/// <param name="DeviceClass">Its device class.</param>
/// <param name="SupportedCommandClasses">Its supported CCs.</param>
/// <param name="ReceiveStatus">Receive status of the request frame.</param>
public sealed record ApplicationUpdateSmartStartHomeId(SerialMessage Raw, ApplicationUpdateType UpdateType, ushort RemoteNodeId,
    byte[] NwiHomeId, DeviceClass DeviceClass, IReadOnlyList<CommandClasses> SupportedCommandClasses, ReceiveStatus ReceiveStatus = default)
    : ApplicationUpdateRequest(Raw, UpdateType)
{
    /// <summary>Whether the node asks for Long Range inclusion (0x87).</summary>
    public bool IsLongRange => UpdateType == ApplicationUpdateType.SmartStartLongRangeHomeIdReceived;

    internal static ApplicationUpdateSmartStartHomeId ParseBody(SerialMessage message, ApplicationUpdateType type, ReadOnlySpan<byte> data,
        SerialApiContext context)
    {
        var reader = new PayloadReader(data);
        var nodeId = reader.ReadNodeId(context.NodeIdType);
        var rxStatus = ReceiveStatus.Parse(reader.ReadByte());
        var homeId = reader.ReadBytes(4).ToArray();
        var ccLength = reader.ReadByte();
        var deviceClass = new DeviceClass(reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
        var ccs = reader.ReadBytes(Math.Min(ccLength, reader.Remaining));
        return new ApplicationUpdateSmartStartHomeId(message, type, nodeId, homeId, deviceClass, CommandClassList.Parse(ccs).Supported, rxStatus);
    }
}

/// <summary>
/// An included SmartStart node powered up and sent its "included node information frame" (0x86): <c>node, RX status,
/// NWI home ID (4)</c>.
/// </summary>
/// <remarks>
/// zwave-js names the type (<c>SmartStart_NodeInfo_Received</c>) but does not parse it; the layout follows the Z-Wave
/// Host API specification. Fields the controller leaves out are null.
/// </remarks>
/// <param name="Raw">The frame.</param>
/// <param name="RemoteNodeId">Node ID field.</param>
/// <param name="ReceiveStatus">Receive status, when present.</param>
/// <param name="NwiHomeId">The node's NWI home ID, when present.</param>
public sealed record ApplicationUpdateSmartStartIncludedNodeInfo(SerialMessage Raw, ushort RemoteNodeId, ReceiveStatus? ReceiveStatus, byte[]? NwiHomeId)
    : ApplicationUpdateRequest(Raw, ApplicationUpdateType.SmartStartNodeInfoReceived)
{
    internal static ApplicationUpdateSmartStartIncludedNodeInfo ParseBody(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context)
    {
        var reader = new PayloadReader(data);
        var nodeId = reader.ReadNodeId(context.NodeIdType);
        ReceiveStatus? rxStatus = reader.HasMore ? Application.ReceiveStatus.Parse(reader.ReadByte()) : null;
        var homeId = reader.Remaining >= 4 ? reader.ReadBytes(4).ToArray() : null;
        return new ApplicationUpdateSmartStartIncludedNodeInfo(message, nodeId, rxStatus, homeId);
    }
}

/// <summary>An update type without a typed form.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="UpdateType">The type.</param>
public sealed record ApplicationUpdateOther(SerialMessage Raw, ApplicationUpdateType UpdateType) : ApplicationUpdateRequest(Raw, UpdateType);

/// <summary>Why the Serial API (re)started.</summary>
public enum SerialApiWakeUpReason : byte
{
    /// <summary>Reset or external interrupt.</summary>
    Reset = 0x00,
    /// <summary>Timer.</summary>
    WakeUpTimer = 0x01,
    /// <summary>Wake-up beam.</summary>
    WakeUpBeam = 0x02,
    /// <summary>Watchdog reset.</summary>
    WatchdogReset = 0x03,
    /// <summary>External interrupt.</summary>
    ExternalInterrupt = 0x04,
    /// <summary>Power-up.</summary>
    PowerUp = 0x05,
    /// <summary>USB suspend.</summary>
    UsbSuspend = 0x06,
    /// <summary>Software reset (soft reset).</summary>
    SoftwareReset = 0x07,
    /// <summary>Emergency watchdog reset.</summary>
    EmergencyWatchdogReset = 0x08,
    /// <summary>Brown-out.</summary>
    BrownoutCircuit = 0x09,
    /// <summary>Unknown reason.</summary>
    Unknown = 0xFF,
}

/// <summary>The controller's Serial API started (after power-up or a reset). Function 0x0A.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="WakeUpReason">Why it started.</param>
/// <param name="WatchdogEnabled">The hardware watchdog runs.</param>
/// <param name="IsListening">The controller is a listening node.</param>
/// <param name="GenericDeviceClass">Its generic device class.</param>
/// <param name="SpecificDeviceClass">Its specific device class.</param>
/// <param name="CommandClasses">Its CCs.</param>
/// <param name="SupportsLongRange">Long Range supported.</param>
public sealed record SerialApiStartedRequest(SerialMessage Raw, SerialApiWakeUpReason WakeUpReason, bool WatchdogEnabled, bool IsListening,
    byte GenericDeviceClass, byte SpecificDeviceClass, CommandClassList CommandClasses, bool SupportsLongRange) : ISerialApiMessage
{
    /// <summary>Parses the frame.</summary>
    public static SerialApiStartedRequest Parse(SerialMessage message)
    {
        var reader = new PayloadReader(message.Payload.Span);
        var reason = (SerialApiWakeUpReason)reader.ReadByte();
        var watchdog = reader.ReadByte() == 0x01;
        var options = reader.ReadByte();
        var generic = reader.ReadByte();
        var specific = reader.ReadByte();
        var ccLength = reader.ReadByte();
        var ccs = CommandClassList.Parse(reader.ReadBytes(Math.Min(ccLength, reader.Remaining)));
        var lr = reader.TryReadByte() is { } protocols && (protocols & 0x01) != 0;
        return new SerialApiStartedRequest(message, reason, watchdog, (options & 0x01) != 0, generic, specific, ccs, lr);
    }
}
