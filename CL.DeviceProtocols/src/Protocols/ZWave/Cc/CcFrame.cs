using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc;

/// <summary>A command class frame split into CC ID, command and payload, plus where it came from.</summary>
/// <remarks>Ported from zwave-js <c>CCRaw.parse</c> (cc/src/lib/CommandClass.ts).</remarks>
/// <param name="CommandClass">The CC.</param>
/// <param name="Command">The command (0 for No Operation and Manufacturer Proprietary).</param>
/// <param name="Payload">Bytes after the command.</param>
/// <param name="NodeId">The node it came from (incoming) or goes to (outgoing).</param>
/// <param name="EndpointIndex">The endpoint.</param>
/// <param name="FrameType">How it was addressed (incoming).</param>
public readonly record struct CcFrame(CommandClasses CommandClass, byte Command, ReadOnlyMemory<byte> Payload, ushort NodeId,
    byte EndpointIndex = 0, FrameType FrameType = FrameType.Singlecast)
{
    /// <summary>Splits raw CC bytes. Throws <see cref="PayloadTooShortException"/> on an empty frame.</summary>
    public static CcFrame Parse(ReadOnlyMemory<byte> data, ushort nodeId, byte endpointIndex = 0, FrameType frameType = FrameType.Singlecast)
    {
        var span = data.Span;
        if (span.Length == 0) throw new PayloadTooShortException(1, 0);
        int idLength = span[0] >= 0xF1 ? 2 : 1;
        if (span.Length < idLength) throw new PayloadTooShortException(idLength, span.Length);
        var cc = (CommandClasses)(idLength == 2 ? (span[0] << 8) | span[1] : span[0]);
        if (cc == CommandClasses.NoOperation) return new CcFrame(cc, 0, ReadOnlyMemory<byte>.Empty, nodeId, endpointIndex, frameType);
        if (cc == CommandClasses.ManufacturerProprietary)
            return new CcFrame(cc, 0, data[idLength..], nodeId, endpointIndex, frameType);
        if (span.Length < idLength + 1) throw new PayloadTooShortException(idLength + 1, span.Length);
        var command = span[idLength];
        var payload = data[(idLength + 1)..];
        if (cc == CommandClasses.TransportService)
        {
            // Only the upper 5 bits are the command; the lower 3 belong to the payload.
            var merged = new byte[payload.Length + 1];
            merged[0] = (byte)(command & 0x07);
            payload.Span.CopyTo(merged.AsSpan(1));
            return new CcFrame(cc, (byte)(command & 0xF8), merged, nodeId, endpointIndex, frameType);
        }
        return new CcFrame(cc, command, payload, nodeId, endpointIndex, frameType);
    }

    /// <summary>A reader over the payload.</summary>
    public PayloadReader Reader() => new(Payload.Span);
}
