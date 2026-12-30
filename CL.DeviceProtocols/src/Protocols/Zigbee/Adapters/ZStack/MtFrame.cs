using CL.DeviceProtocols.Protocols.Zigbee.Core;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;

/// <summary>The kinds of frames.</summary>
internal enum MtType : byte
{
    /// <summary>A request that is answered with <see cref="Answer"/> at once.</summary>
    Request = 1,
    /// <summary>Something without an answer, in both directions: a reset, or what the stick tells.</summary>
    Event = 2,
    /// <summary>The answer to a request.</summary>
    Answer = 3,
}

/// <summary>The parts of the firmware.</summary>
internal enum MtSystem : byte
{
    /// <summary>Only in answers: the stick does not know the request.</summary>
    Unknown = 0,
    /// <summary>The stick itself, and its memory.</summary>
    Sys = 1,
    /// <summary>Messages.</summary>
    Af = 4,
    /// <summary>Device objects, and the network.</summary>
    Zdo = 5,
    /// <summary>The simple interface of Z-Stack 1.2.</summary>
    Sapi = 6,
    /// <summary>Helpers.</summary>
    Util = 7,
    /// <summary>Commissioning of Zigbee 3.0.</summary>
    Commissioning = 15,
}

/// <summary>One frame of the serial protocol of Texas Instruments (MT): start byte, length, two command bytes, data and a check sum.</summary>
/// <remarks>Ported from zigbee-herdsman <c>adapter/z-stack/unpi/frame.ts</c>.</remarks>
/// <param name="Type">The kind.</param>
/// <param name="System">The part of the firmware.</param>
/// <param name="Command">The command.</param>
/// <param name="Data">The data.</param>
internal sealed record MtFrame(MtType Type, MtSystem System, byte Command, byte[] Data)
{
    public const byte Start = 0xFE;
    public const int MaxData = 250;

    public byte[] ToBytes()
    {
        var bytes = new byte[Data.Length + 5];
        bytes[0] = Start;
        bytes[1] = (byte)Data.Length;
        bytes[2] = (byte)((byte)Type << 5 | (byte)System & 0x1F);
        bytes[3] = Command;
        Data.CopyTo(bytes, 4);
        bytes[^1] = Sum(bytes.AsSpan(1..^1));
        return bytes;
    }

    public static byte Sum(ReadOnlySpan<byte> bytes)
    {
        byte sum = 0;
        foreach (var b in bytes) sum ^= b;
        return sum;
    }

    /// <summary>Reads the data.</summary>
    public ZigbeeReader Reader() => new(Data);

    public bool Is(MtSystem system, byte command) => System == system && Command == command;

    /// <summary>Without the data: it can have keys.</summary>
    public override string ToString() => $"{Type} {System} 0x{Command:X2}, {Data.Length} bytes";
}

/// <summary>Cuts what comes in into frames. After rubbish it goes on with the next frame that has a right check sum.</summary>
internal sealed class MtParser
{
    private readonly List<byte> _bytes = [];

    public IReadOnlyList<MtFrame> Push(ReadOnlySpan<byte> received)
    {
        _bytes.AddRange(received);
        List<MtFrame> frames = [];
        while (true)
        {
            var start = _bytes.IndexOf(MtFrame.Start);
            _bytes.RemoveRange(0, start < 0 ? _bytes.Count : start);
            if (_bytes.Count < 2) return frames;
            int length = _bytes[1];
            if (length <= MtFrame.MaxData)
            {
                if (_bytes.Count < length + 5) return frames;
                var frame = _bytes.GetRange(0, length + 5).ToArray();
                if (MtFrame.Sum(frame.AsSpan(1..^1)) == frame[^1])
                {
                    frames.Add(new MtFrame((MtType)(frame[2] >> 5), (MtSystem)(frame[2] & 0x1F), frame[3], frame[4..^1]));
                    _bytes.RemoveRange(0, frame.Length);
                    continue;
                }
            }
            // It was no start, or a byte got lost: a good frame can begin right behind it.
            _bytes.RemoveAt(0);
        }
    }
}
