using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>Reassembles one Transport Service datagram (zwave-js <c>TransportServiceRX</c> machine, simplified).</summary>
/// <param name="nodeId">The sender.</param>
/// <param name="sessionId">Session.</param>
/// <param name="datagramSize">Total size.</param>
public sealed class TransportServiceSession(ushort nodeId, byte sessionId, int datagramSize)
{
    private readonly byte[] _buffer = new byte[datagramSize];
    private readonly bool[] _received = new bool[datagramSize];

    /// <summary>The sender.</summary>
    public ushort NodeId => nodeId;

    /// <summary>Session.</summary>
    public byte SessionId => sessionId;

    /// <summary>Total size.</summary>
    public int DatagramSize => datagramSize;

    /// <summary>When the last segment arrived (for the missing-segment timer).</summary>
    public long LastActivity { get; private set; } = Environment.TickCount64;

    /// <summary>Whether every byte arrived.</summary>
    public bool IsComplete => _received.All(r => r);

    /// <summary>The datagram (valid when complete).</summary>
    public byte[] Datagram => _buffer;

    /// <summary>Adds a segment; returns false when it does not fit.</summary>
    public bool Add(int offset, byte[] part)
    {
        if (offset < 0 || offset + part.Length > datagramSize) return false;
        part.CopyTo(_buffer, offset);
        for (var i = 0; i < part.Length; i++) _received[offset + i] = true;
        LastActivity = Environment.TickCount64;
        return true;
    }

    /// <summary>Offset of the first missing byte, or null.</summary>
    public int? FirstMissingOffset
    {
        get
        {
            var i = Array.IndexOf(_received, false);
            return i < 0 ? null : i;
        }
    }

    /// <summary>Creates a session from a first segment.</summary>
    public static TransportServiceSession Start(ushort nodeId, TransportServiceFirstSegment first)
    {
        var s = new TransportServiceSession(nodeId, first.SessionId, first.DatagramSize);
        s.Add(0, first.PartialDatagram);
        return s;
    }
}
