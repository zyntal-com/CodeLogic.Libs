using System.Text;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;

/// <summary>Tells from the first bytes whether the Serial API, the bootloader or an end device command line is talking.</summary>
/// <remarks>
/// Ported from zwave-js <c>SerialModeSwitch</c>. Added here: CAN bytes at the start decide nothing. A bootloader that was
/// left in the middle of an upload answers the first NAK with CAN CAN CAN and then prints its menu.
/// </remarks>
internal sealed class SerialModeDetector
{
    private const byte Nak = (byte)SerialFrameHeader.Nak;
    private const byte Can = (byte)SerialFrameHeader.Can;

    private bool _possiblyCli;
    private byte[] _pending = [];

    public void Reset()
    {
        _possiblyCli = false;
        _pending = [];
    }

    /// <summary>
    /// Looks at a chunk. Returns the mode, <see cref="SerialMode.Unknown"/> while undecided, and the bytes to pass on to
    /// the parser of that mode (of the Serial API while undecided).
    /// </summary>
    public (SerialMode Mode, ReadOnlyMemory<byte> Data) Inspect(ReadOnlyMemory<byte> chunk)
    {
        if (chunk.Span is [Nak])
        {
            // The command line answers a NAK with a NAK, but the Serial API may also not have understood a frame.
            _possiblyCli = true;
            return (SerialMode.Unknown, chunk);
        }
        if (_pending.Length > 0)
        {
            chunk = (byte[])[.. _pending, .. chunk.Span];
            _pending = [];
        }
        var span = chunk.Span;
        // Some hosts receive the line break in front of the menu or the prompt on its own. It does not tell the modes
        // apart: look at it together with the next chunk.
        if (!span.ContainsAnyExcept((byte)0x00, (byte)0x0A, (byte)0x0D))
        {
            _pending = chunk.ToArray();
            return (SerialMode.Unknown, ReadOnlyMemory<byte>.Empty);
        }
        var text = span.TrimStart(Can);
        if (text.IsEmpty) return (SerialMode.Unknown, chunk);
        return (Classify(text), chunk);
    }

    private SerialMode Classify(ReadOnlySpan<byte> data)
    {
        var text = Encoding.Latin1.GetString(data).Trim('\0', ' ', '\t', '\r', '\n', '\v', '\f');
        if (text.StartsWith(BootloaderParser.MenuPreamble, StringComparison.Ordinal)) return SerialMode.Bootloader;
        if (text.Split('\n').Any(line => line == ">" || line.StartsWith("> ", StringComparison.Ordinal))) return SerialMode.Cli;
        var printable = false;
        foreach (var b in data)
        {
            if (b is >= 0x20 and <= 0x7E) printable = true;
            else if (b is not (0x00 or 0x0A or 0x0D)) return SerialMode.SerialApi;
        }
        if (!printable) return SerialMode.SerialApi;
        return _possiblyCli ? SerialMode.Cli : SerialMode.Bootloader;
    }
}
