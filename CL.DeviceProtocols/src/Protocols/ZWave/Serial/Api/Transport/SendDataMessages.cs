using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Transport;

// Ported from zwave-js serial/src/serialapi/transport/SendDataMessages.ts and SendDataBridgeMessages.ts.
// These put frames on the air. The CC bytes are passed in ready-made; the CC layer (tier B) builds them.

/// <summary>Base of the SendData family: response "was sent", then a callback with the transmit status.</summary>
public abstract class SendDataRequestBase : SerialApiRequest<SendDataTransmitReport>
{
    /// <summary>Creates the request.</summary>
    /// <param name="commandBytes">The command class frame to send (at most the controller's maximum payload).</param>
    /// <param name="transmitOptions">Transmit options.</param>
    protected SendDataRequestBase(ReadOnlyMemory<byte> commandBytes, TransmitOptions transmitOptions)
    {
        if (commandBytes.Length > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(commandBytes), "A command frame is at most 255 bytes.");
        CommandBytes = commandBytes;
        TransmitOptions = transmitOptions;
    }

    /// <summary>The command class frame.</summary>
    public ReadOnlyMemory<byte> CommandBytes { get; }

    /// <summary>Transmit options.</summary>
    public TransmitOptions TransmitOptions { get; }

    /// <inheritdoc/>
    public override bool ExpectsResponse => true;

    /// <inheritdoc/>
    public override bool ExpectsCallback => true;

    /// <inheritdoc/>
    public override bool IsSendData => true;

    /// <summary>Whether the callback carries a TX report (only singlecast).</summary>
    protected virtual bool HasTxReport => true;

    /// <inheritdoc/>
    public override ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) =>
        new SendDataResponse(message, new PayloadReader(message.Payload.Span).ReadByte() != 0);

    /// <inheritdoc/>
    public override ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context)
    {
        var reader = new PayloadReader(message.Payload.Span);
        var callbackId = reader.ReadByte();
        var status = (TransmitStatus)reader.ReadByte();
        var report = HasTxReport ? TxReport.Parse(message.Payload.Span[2..], includeAck: status != TransmitStatus.NoAck) : null;
        return new SendDataTransmitReport(message, callbackId, status, report);
    }

    /// <summary>Writes the CC length, the CC bytes and the trailing options.</summary>
    protected void WriteCommand(PayloadWriter writer) => writer.Byte((byte)CommandBytes.Length).Bytes(CommandBytes.Span);
}

/// <summary>Whether the controller queued the frame for sending.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="WasSent">Queued. False means the controller is busy; try again later.</param>
public sealed record SendDataResponse(SerialMessage Raw, bool WasSent) : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => WasSent;
}

/// <summary>Outcome of the transmission.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="CallbackId">The callback ID.</param>
/// <param name="TransmitStatus">Outcome.</param>
/// <param name="TxReport">Transmission details, when the controller sends them.</param>
public sealed record SendDataTransmitReport(SerialMessage Raw, byte CallbackId, TransmitStatus TransmitStatus, TxReport? TxReport)
    : ISerialApiMessage, ISuccessIndicator
{
    /// <inheritdoc/>
    public bool IsOk => TransmitStatus == TransmitStatus.Ok;
}

/// <summary>Sends a command to one node: <c>node, length, CC, options, callback</c>.</summary>
/// <param name="nodeId">The target node.</param>
/// <param name="commandBytes">The command class frame.</param>
/// <param name="transmitOptions">Transmit options.</param>
public sealed class SendDataRequest(ushort nodeId, ReadOnlyMemory<byte> commandBytes, TransmitOptions transmitOptions = TransmitOptions.Default)
    : SendDataRequestBase(commandBytes, transmitOptions)
{
    /// <summary>The target node.</summary>
    public ushort NodeId => nodeId;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SendData;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        writer.NodeId(nodeId, context.NodeIdType);
        WriteCommand(writer);
        writer.Byte((byte)TransmitOptions).Byte(CallbackId);
    }
}

/// <summary>Sends a command to one node from a (virtual) source node: <c>source, node, length, CC, options, 4 × 0, callback</c>.</summary>
/// <param name="sourceNodeId">The sending node (the controller or one of its virtual nodes).</param>
/// <param name="nodeId">The target node.</param>
/// <param name="commandBytes">The command class frame.</param>
/// <param name="transmitOptions">Transmit options.</param>
public sealed class SendDataBridgeRequest(ushort sourceNodeId, ushort nodeId, ReadOnlyMemory<byte> commandBytes,
    TransmitOptions transmitOptions = TransmitOptions.Default) : SendDataRequestBase(commandBytes, transmitOptions)
{
    /// <summary>The target node.</summary>
    public ushort NodeId => nodeId;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SendDataBridge;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        writer.NodeId(sourceNodeId, context.NodeIdType).NodeId(nodeId, context.NodeIdType);
        WriteCommand(writer);
        // Four reserved route bytes.
        writer.Byte((byte)TransmitOptions).UInt32(0).Byte(CallbackId);
    }
}

/// <summary>Sends a command to several nodes: <c>count, nodes, length, CC, options, callback</c>. No TX report.</summary>
public sealed class SendDataMulticastRequest : SendDataRequestBase
{
    private readonly ushort[] _nodeIds;

    /// <summary>Creates the request.</summary>
    /// <param name="nodeIds">The target nodes.</param>
    /// <param name="commandBytes">The command class frame.</param>
    /// <param name="transmitOptions">Transmit options.</param>
    public SendDataMulticastRequest(IEnumerable<ushort> nodeIds, ReadOnlyMemory<byte> commandBytes,
        TransmitOptions transmitOptions = TransmitOptions.Default) : base(commandBytes, transmitOptions)
    {
        _nodeIds = [.. nodeIds];
        if (_nodeIds.Length is 0 or > byte.MaxValue) throw new ArgumentException("A multicast needs 1 to 255 target nodes.", nameof(nodeIds));
    }

    /// <summary>The target nodes.</summary>
    public IReadOnlyList<ushort> NodeIds => _nodeIds;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SendDataMulticast;

    /// <inheritdoc/>
    protected override bool HasTxReport => false;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        writer.Byte((byte)_nodeIds.Length);
        foreach (var id in _nodeIds) writer.NodeId(id, context.NodeIdType);
        WriteCommand(writer);
        writer.Byte((byte)TransmitOptions).Byte(CallbackId);
    }
}

/// <summary>Sends a command to several nodes from a (virtual) source node: <c>source, count, nodes, length, CC, options, callback</c>.</summary>
public sealed class SendDataMulticastBridgeRequest : SendDataRequestBase
{
    private readonly ushort _sourceNodeId;
    private readonly ushort[] _nodeIds;

    /// <summary>Creates the request.</summary>
    /// <param name="sourceNodeId">The sending node.</param>
    /// <param name="nodeIds">The target nodes.</param>
    /// <param name="commandBytes">The command class frame.</param>
    /// <param name="transmitOptions">Transmit options.</param>
    public SendDataMulticastBridgeRequest(ushort sourceNodeId, IEnumerable<ushort> nodeIds, ReadOnlyMemory<byte> commandBytes,
        TransmitOptions transmitOptions = TransmitOptions.Default) : base(commandBytes, transmitOptions)
    {
        _sourceNodeId = sourceNodeId;
        _nodeIds = [.. nodeIds];
        if (_nodeIds.Length is 0 or > byte.MaxValue) throw new ArgumentException("A multicast needs 1 to 255 target nodes.", nameof(nodeIds));
    }

    /// <summary>The target nodes.</summary>
    public IReadOnlyList<ushort> NodeIds => _nodeIds;

    /// <inheritdoc/>
    public override FunctionType Function => FunctionType.SendDataMulticastBridge;

    /// <inheritdoc/>
    protected override bool HasTxReport => false;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, SerialApiContext context)
    {
        writer.NodeId(_sourceNodeId, context.NodeIdType).Byte((byte)_nodeIds.Length);
        foreach (var id in _nodeIds) writer.NodeId(id, context.NodeIdType);
        WriteCommand(writer);
        writer.Byte((byte)TransmitOptions).Byte(CallbackId);
    }
}
