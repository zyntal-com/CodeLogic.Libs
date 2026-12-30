using CL.DeviceProtocols.Protocols.Zigbee.Core;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;

/// <summary>What an ASH frame is.</summary>
internal enum AshFrameType
{
    /// <summary>It has an EZSP frame in it.</summary>
    Data,
    /// <summary>Confirms data frames.</summary>
    Ack,
    /// <summary>Asks for data frames again.</summary>
    Nak,
    /// <summary>Asks the stick to start again.</summary>
    Reset,
    /// <summary>The stick started again.</summary>
    ResetAck,
    /// <summary>The stick gave up.</summary>
    Error,
    /// <summary>Something that does not exist, or has a wrong length.</summary>
    Invalid,
}

/// <summary>
/// A frame of ASH, the protocol that Silicon Labs sticks use to get frames over a serial line without losing any (UG101). Data is mixed with a fixed pattern, so that
/// long runs of the same byte do not occur.
/// </summary>
/// <remarks>Ported from zigbee-herdsman <c>adapter/ember/uart/ash.ts</c>.</remarks>
/// <param name="Control">The first byte: what it is, and its numbers.</param>
/// <param name="Data">The bytes after it, as they are on the wire.</param>
internal readonly record struct AshFrame(byte Control, byte[] Data)
{
    public const byte Flag = 0x7E, Escape = 0x7D, XOn = 0x11, XOff = 0x13, Substitute = 0x18, Cancel = 0x1A, Wake = 0xFF;
    public const byte Reset = 0xC0, ResetAck = 0xC1, Error = 0xC2, Ack = 0x80, Nak = 0xA0;

    /// <summary>The version of ASH.</summary>
    public const byte Version = 2;

    /// <summary>The most and the fewest bytes of an EZSP frame.</summary>
    public const int MaxData = 220, MinData = 3;

    /// <summary>What it is.</summary>
    public AshFrameType Type => Control switch
    {
        ResetAck => Data.Length == 2 ? AshFrameType.ResetAck : AshFrameType.Invalid,
        Error => Data.Length == 2 ? AshFrameType.Error : AshFrameType.Invalid,
        < 0x80 => Data.Length is >= MinData and <= MaxData ? AshFrameType.Data : AshFrameType.Invalid,
        _ when (Control & 0xE0) == Ack => Data.Length == 0 ? AshFrameType.Ack : AshFrameType.Invalid,
        _ when (Control & 0xE0) == Nak => Data.Length == 0 ? AshFrameType.Nak : AshFrameType.Invalid,
        Reset => Data.Length == 0 ? AshFrameType.Reset : AshFrameType.Invalid,
        _ => AshFrameType.Invalid,
    };

    /// <summary>The number of a data frame.</summary>
    public int Number => Control >> 4 & 7;

    /// <summary>The number of the frame that the other side expects next: all before it arrived.</summary>
    public int AckNumber => Control & 7;

    /// <summary>Whether a data frame was sent before already.</summary>
    public bool IsRepeated => (Control & 0x08) != 0;

    /// <summary>The bytes for the wire: with its check sum, and with a flag at the end.</summary>
    public static byte[] Encode(byte control, ReadOnlySpan<byte> data)
    {
        var plain = new byte[data.Length + 3];
        plain[0] = control;
        data.CopyTo(plain.AsSpan(1));
        var crc = ZigbeeCrypto.Crc16CcittFalse(plain.AsSpan(..^2));
        plain[^2] = (byte)(crc >> 8);
        plain[^1] = (byte)crc;
        var wire = new List<byte>(plain.Length + 8);
        foreach (var b in plain)
        {
            if (b is Flag or Escape or XOn or XOff or Substitute or Cancel)
            {
                wire.Add(Escape);
                wire.Add((byte)(b ^ 0x20));
            }
            else wire.Add(b);
        }
        wire.Add(Flag);
        return [.. wire];
    }

    /// <summary>Mixes data with the fixed pattern, or takes it out again.</summary>
    public static byte[] Mix(ReadOnlySpan<byte> data)
    {
        var mixed = data.ToArray();
        byte pattern = 0x42;
        for (var i = 0; i < mixed.Length; i++)
        {
            mixed[i] ^= pattern;
            pattern = (byte)((pattern & 1) != 0 ? pattern >> 1 ^ 0xB8 : pattern >> 1);
        }
        return mixed;
    }
}

/// <summary>Finds the frames in what comes in.</summary>
internal sealed class AshParser
{
    private readonly List<byte> _bytes = new(256);
    private bool _escaped, _damaged;

    /// <summary>Takes a byte.</summary>
    /// <param name="b">The byte.</param>
    /// <param name="frame">The frame that is complete with it.</param>
    /// <param name="badControl">The first byte of a frame that is complete with it, but damaged; null when there is none.</param>
    /// <returns>Whether there is a frame.</returns>
    public bool Push(byte b, out AshFrame frame, out byte? badControl)
    {
        frame = default;
        badControl = null;
        switch (b)
        {
            case AshFrame.XOn or AshFrame.XOff: // flow control of the line, never part of a frame
                return false;
            case AshFrame.Cancel:
                Clear();
                return false;
            case AshFrame.Substitute:
                _damaged = true;
                return false;
            case AshFrame.Escape:
                _escaped = true;
                return false;
            case AshFrame.Flag:
                var bytes = _bytes.ToArray();
                var damaged = _damaged || bytes.Length > AshFrame.MaxData + 3;
                Clear();
                if (bytes.Length == 0) return false;
                if (damaged || bytes.Length < 3 || ZigbeeCrypto.Crc16CcittFalse(bytes.AsSpan(..^2)) != (bytes[^2] << 8 | bytes[^1]))
                {
                    badControl = bytes[0];
                    return false;
                }
                frame = new AshFrame(bytes[0], bytes[1..^2]);
                return true;
            case AshFrame.Wake when _bytes.Count == 0 && !_escaped: // between frames it says that there is something to fetch
                return false;
            default:
                if (_bytes.Count <= AshFrame.MaxData + 3) _bytes.Add(_escaped ? (byte)(b ^ 0x20) : b);
                _escaped = false;
                return false;
        }
    }

    private void Clear()
    {
        _bytes.Clear();
        _escaped = _damaged = false;
    }
}
