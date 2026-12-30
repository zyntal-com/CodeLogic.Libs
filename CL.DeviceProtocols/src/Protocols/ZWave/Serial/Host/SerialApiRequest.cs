using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

/// <summary>
/// A command the host sends to the controller. Subclasses say which answers it expects and parse them; the host
/// runs the exchange (<see cref="SerialApiHost.ExecuteAsync"/>).
/// </summary>
/// <remarks>
/// Ported from zwave-js <c>Message</c> (<c>expectsAck</c>, <c>expectsResponse</c>, <c>expectsCallback</c>,
/// <c>isExpectedResponse</c>, <c>isExpectedCallback</c>, <c>@priority</c>). zwave-js parses answers through a global
/// registry and a <c>requestStorage</c> side channel; here the request parses its own answers, so it can use what it
/// sent (e.g. the requested node ID).
/// </remarks>
public abstract class SerialApiRequest
{
    /// <summary>The function ID.</summary>
    public abstract FunctionType Function { get; }

    /// <summary>Default queue priority.</summary>
    public virtual MessagePriority Priority => MessagePriority.Normal;

    /// <summary>Whether the controller ACKs the frame. False for commands after which the controller stops talking Serial API.</summary>
    public virtual bool ExpectsAck => true;

    /// <summary>Whether a response follows the ACK.</summary>
    public virtual bool ExpectsResponse => false;

    /// <summary>Whether a callback follows (after the response, if any).</summary>
    public virtual bool ExpectsCallback => false;

    /// <summary>Whether the frame carries a callback ID. Usually the same as <see cref="ExpectsCallback"/>.</summary>
    public virtual bool NeedsCallbackId => ExpectsCallback;

    /// <summary>True for SendData-type commands, which get the SendData timeouts and abort rules.</summary>
    public virtual bool IsSendData => false;

    /// <summary>Overrides the response timeout.</summary>
    public virtual TimeSpan? ResponseTimeout => null;

    /// <summary>Overrides the callback timeout.</summary>
    public virtual TimeSpan? CallbackTimeout => null;

    /// <summary>The callback ID the host assigned (1–255), or 0.</summary>
    public byte CallbackId { get; internal set; }

    /// <summary>Writes the payload (everything after the function ID).</summary>
    protected abstract void WritePayload(PayloadWriter writer, SerialApiContext context);

    /// <summary>Builds the frame to send.</summary>
    public SerialMessage ToMessage(SerialApiContext context)
    {
        var writer = new PayloadWriter();
        WritePayload(writer, context);
        return new SerialMessage(MessageType.Request, Function, writer.ToArray());
    }

    /// <summary>Whether <paramref name="message"/> is this command's response.</summary>
    public virtual bool IsExpectedResponse(SerialMessage message) =>
        ExpectsResponse && message.Type == MessageType.Response && message.Function == Function;

    /// <summary>
    /// Whether <paramref name="message"/> is this command's callback: a request with the same function and callback
    /// ID. Some controllers send callbacks with function 0 and no ID; zwave-js accepts those, and so do we.
    /// </summary>
    public virtual bool IsExpectedCallback(SerialMessage message)
    {
        if (!ExpectsCallback || message.Type != MessageType.Request) return false;
        if ((byte)message.Function == 0) return true;
        if (message.Function != Function) return false;
        if (!NeedsCallbackId) return true;
        return message.Payload.Length > 0 && message.Payload.Span[0] == CallbackId;
    }

    /// <summary>Parses the response. Throwing <see cref="PayloadTooShortException"/> reports a malformed answer.</summary>
    public virtual ISerialApiMessage ParseResponse(SerialMessage message, SerialApiContext context) => new RawSerialApiMessage(message);

    /// <summary>Parses a callback.</summary>
    public virtual ISerialApiMessage ParseCallback(SerialMessage message, SerialApiContext context) => new RawSerialApiMessage(message);

    /// <inheritdoc/>
    public override string ToString() => $"{Function}{(CallbackId != 0 ? $" (callback {CallbackId})" : "")}";
}
