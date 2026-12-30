using System.Collections.Concurrent;
using System.Threading.Channels;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Zigbee.Ember;

/// <summary>
/// A Silicon Labs stick in memory, down to the bytes on the line. The layouts of its answers are written out here from the reference (UG100) and zigbee-herdsman's
/// <c>buffalo.ts</c>, for old (13) and new (14 and later) versions.
/// </summary>
internal sealed class FakeNcp(int version = 14) : IByteTransport
{
    public static readonly IeeeAddress Address = new(0x00124B0011223344);
    private readonly Channel<byte[]> _toHost = Channel.CreateUnbounded<byte[]>();
    private readonly AshParser _parser = new();
    private readonly Lock _gate = new();
    private int _next, _expected;
    private bool _versionAsked;

    public int Version { get; } = version;
    public string Name => "fake";
    public bool IsOpen { get; private set; }

    /// <summary>Every byte that the host wrote.</summary>
    public List<byte> Written { get; } = [];
    /// <summary>Every command of the host, with its parameters.</summary>
    public ConcurrentQueue<(EzspId Id, byte[] Data)> Commands { get; } = new();
    /// <summary>Another answer than the usual one, by command; null as the answer for none at all.</summary>
    public Dictionary<EzspId, Func<byte[], byte[]?>> Answers { get; } = [];

    // ── What is stored in it ────────────────────────────────────────────────

    public ushort Pan { get; set; } = 0x1A62;
    public ulong ExtendedPan { get; set; } = 0xDDDDDDDDDDDDDD01;
    public byte RadioChannel { get; set; } = 15;
    public byte UpdateId { get; set; } = 3;
    public byte NodeType { get; set; } = 1;
    public bool HasNetwork { get; set; } = true;
    public byte[] NetworkKey { get; set; } = [.. Enumerable.Range(1, 16).Select(i => (byte)i)];
    public byte[] LinkKey { get; set; } = [.. Enumerable.Range(101, 16).Select(i => (byte)i)];
    public uint FrameCounter { get; set; } = 123_456;
    public byte KeySequence { get; set; } = 1;
    public Dictionary<int, (ulong Address, byte[] Key)> KeyTable { get; } = [];
    public ushort SecurityBits { get; private set; }

    // ── The line ────────────────────────────────────────────────────────────

    /// <summary>How many resets it does not answer.</summary>
    public int IgnoredResets { get; set; }
    /// <summary>Changes a frame before it goes to the host, or drops it with null. Only data frames.</summary>
    public Func<byte[], byte[]?>? Disturb { get; set; }
    /// <summary>Data frames of the host that get lost, by how many came before.</summary>
    public HashSet<int> Lose { get; } = [];
    private int _dataFrames;

    public Task<Result> OpenAsync(CancellationToken cancellationToken = default) { IsOpen = true; return Task.FromResult(Result.Success()); }
    public Task CloseAsync() { IsOpen = false; _toHost.Writer.TryComplete(); return Task.CompletedTask; }
    public async ValueTask DisposeAsync() => await CloseAsync();
    public void Unplug() => _toHost.Writer.TryComplete();
    public void Raw(params byte[] bytes) => _toHost.Writer.TryWrite(bytes);
    public void Raw(string hex) => Raw(Convert.FromHexString(hex));

    private byte[] _rest = [];

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_rest.Length == 0)
        {
            try { _rest = await _toHost.Reader.ReadAsync(cancellationToken); }
            catch (ChannelClosedException) { return 0; }
        }
        var n = Math.Min(buffer.Length, _rest.Length);
        _rest.AsSpan(0, n).CopyTo(buffer.Span);
        _rest = _rest[n..];
        return n;
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            Written.AddRange(data.Span);
            foreach (var b in data.Span)
                if (_parser.Push(b, out var frame, out _)) OnFrame(frame);
        }
        return ValueTask.CompletedTask;
    }

    private void OnFrame(AshFrame frame)
    {
        if (frame.Type == AshFrameType.Reset)
        {
            if (IgnoredResets-- > 0) return;
            (_next, _expected, _versionAsked) = (0, 0, false);
            Raw("1ac1020b0a527e"); // as a real stick sends it (herdsman's RECD_RSTACK_BYTES)
            return;
        }
        if (frame.Type != AshFrameType.Data || Lose.Contains(_dataFrames++) || frame.Number != _expected) return;
        _expected = _expected + 1 & 7;
        Raw(AshFrame.Encode((byte)(0x80 | _expected), []));
        OnCommand(AshFrame.Mix(frame.Data));
    }

    private void SendEzsp(byte[] ezsp)
    {
        lock (_gate)
        {
            var frame = AshFrame.Encode((byte)(_next << 4 | _expected), AshFrame.Mix(ezsp));
            _next = _next + 1 & 7;
            if (Disturb is { } disturb) frame = disturb(frame);
            if (frame is not null) Raw(frame);
        }
    }

    /// <summary>Tells something by itself.</summary>
    public void Tell(EzspId id, Action<ZigbeeWriter> write)
    {
        var w = new ZigbeeWriter().Byte(0).Byte(0x90).Byte(1).UInt16((ushort)id);
        write(w);
        SendEzsp(w.ToArray());
    }

    public void TellStatus(SlStatus status, byte old) => Tell(EzspId.StackStatus, w => Status(w, status, old));
    private ZigbeeWriter Status(ZigbeeWriter w, SlStatus status, byte old) => Version >= 14 ? w.UInt32((uint)status) : w.Byte(old);

    // ── EZSP ────────────────────────────────────────────────────────────────

    private void OnCommand(byte[] f)
    {
        var isShort = !_versionAsked;
        _versionAsked = true;
        var id = isShort ? (EzspId)f[2] : (EzspId)(f[3] | f[4] << 8);
        if (!isShort) Assert.Equal(1, f[2]);
        var data = f[(isShort ? 3 : 5)..];
        Commands.Enqueue((id, data));
        var after = new List<Action>();
        var answer = Answers.TryGetValue(id, out var other) ? other(data) : Answer(id, data, after);
        if (answer is null) return;
        SendEzsp(isShort ? [f[0], 0x80, (byte)id, .. answer] : [f[0], 0x80, 1, f[3], f[4], .. answer]);
        foreach (var a in after) a();
    }

    public byte[] Ok => Version >= 14 ? [0, 0, 0, 0] : [0];
    public byte[] Refuse(SlStatus status, byte old) => Status(new ZigbeeWriter(), status, old).ToArray();

    private byte[] Answer(EzspId id, byte[] d, List<Action> after)
    {
        var r = new ZigbeeReader(d);
        switch (id)
        {
            case EzspId.Version: return [(byte)Version, 2, 0x30, 0x74];
            case EzspId.GetValue: return [.. Ok, 7, 0x2A, 0x01, 7, 4, 3, 0, 0xAA];
            case EzspId.GetEui64: return Address.ToWire();
            case EzspId.GetMfgToken: return [16, .. "SkyConnect v1.0\xFF"u8.ToArray()[..15], 0xFF];
            case EzspId.GetExtendedValue: return [.. Refuse(SlStatus.EzspError, 0x36), 2, 0, 0];
            case EzspId.SetManufacturerCode or EzspId.ClearTransientLinkKeys: return [];
            case EzspId.NetworkInit:
                if (!HasNetwork) return Refuse(SlStatus.NotJoined, 0x93);
                after.Add(() => TellStatus(SlStatus.NetworkUp, 0x90));
                return Ok;
            case EzspId.LeaveNetwork:
                Assert.Equal(Version >= 14 ? 1 : 0, d.Length);
                HasNetwork = false;
                after.Add(() => TellStatus(SlStatus.NetworkDown, 0x91));
                return Ok;
            case EzspId.GetNetworkParameters:
                return new ZigbeeWriter().Bytes(Ok).Byte(NodeType).UInt(ExtendedPan, 8).UInt16(Pan).Byte(8).Byte(RadioChannel).Byte(0).UInt16(0).Byte(UpdateId).UInt32(0x07FFF800).ToArray();
            case EzspId.SetValue when d[0] == (byte)EzspValue.NwkFrameCounter:
                FrameCounter = BitConverter.ToUInt32(d, 2);
                return Ok;
            case EzspId.SetInitialSecurityState:
                SecurityBits = r.ReadUInt16();
                LinkKey = r.ReadBytes(16);
                NetworkKey = r.ReadBytes(16);
                KeySequence = r.ReadByte();
                Assert.Equal(8, r.Remaining);
                if ((SecurityBits & 0x1000) == 0) FrameCounter = 0;
                return Ok;
            case EzspId.FormNetwork:
                if (HasNetwork) return Refuse(SlStatus.InvalidState, 0x70);
                ExtendedPan = r.ReadUInt(8);
                Pan = r.ReadUInt16();
                r.ReadByte();
                RadioChannel = r.ReadByte();
                r.Skip(3);
                UpdateId = r.ReadByte();
                Assert.Equal(0x07FFF800u, r.ReadUInt32());
                HasNetwork = true;
                after.Add(() => TellStatus(SlStatus.NetworkUp, 0x90));
                return Ok;
            case EzspId.GetConfiguration: return [.. Ok, 4, 0];
            case EzspId.GetNetworkKeyInfo: return new ZigbeeWriter().UInt32(0).Byte(1).Byte(0).Byte(KeySequence).Byte(0).UInt32(FrameCounter).ToArray();
            case EzspId.ExportKey:
                Assert.Equal(18, d.Length);
                var key = d[0] == 1 ? NetworkKey : LinkKey;
                return Version >= 14 ? [0, 0, 0, 0, .. key, .. d] : [.. key, 0, 0, 0, 0];
            case EzspId.ImportLinkKey:
                KeyTable[r.ReadByte()] = (r.ReadUInt(8), r.ReadBytes(16));
                return [0, 0, 0, 0];
            case EzspId.EraseKeyTableEntry:
                return KeyTable.Remove(d[0]) ? Ok : Refuse(SlStatus.NotFound, 0xB1);
            case EzspId.ExportLinkKeyByIndex:
                var there = KeyTable.TryGetValue(d[0], out var entry);
                var w = new ZigbeeWriter();
                if (Version >= 14) w.UInt32(there ? 0 : (uint)SlStatus.NotFound).Byte(4).Byte(d[0]).UInt16(0).UInt(entry.Address, 8).Byte(0).Byte(0).UInt32(0);
                else w.UInt(entry.Address, 8);
                w.Bytes(entry.Key ?? new byte[16]).UInt16(0).UInt32(77).UInt32(88).UInt16(0);
                if (Version < 14) w.UInt32(there ? 0 : (uint)SlStatus.NotFound);
                return w.ToArray();
            case EzspId.ImportTransientKey:
                Assert.Equal(Version >= 14 ? 24 : 25, d.Length);
                return [0, 0, 0, 0];
            case EzspId.SetSourceRouteDiscoveryMode: return [0x10, 0x27, 0, 0];
            case EzspId.SendUnicast:
                after.Add(() => Delivered(d, true));
                return [.. Ok, 0x9A];
            case EzspId.SendBroadcast or EzspId.SendMulticast: return [.. Ok, 0x9B];
            default: return Ok;
        }
    }

    /// <summary>Tells whether a message arrived.</summary>
    /// <param name="command">The command that sent it.</param>
    /// <param name="ok">Whether it did.</param>
    public void Delivered(byte[] command, bool ok) => Tell(EzspId.MessageSent, w =>
    {
        // Type and destination, the APS frame, the tag.
        if (Version >= 14) w.UInt32(ok ? 0 : 0x0C02u).Bytes(command.AsSpan(0, 16)).Byte(0);
        else w.Bytes(command.AsSpan(0, 15)).Byte(ok ? (byte)0 : (byte)0x66).Byte(0);
    });

    /// <summary>A message from a device.</summary>
    public void Message(byte type, ushort profile, ushort cluster, byte from, byte to, ushort group, ushort sender, byte[] data) => Tell(EzspId.IncomingMessage, w =>
    {
        w.Byte(type).UInt16(profile).UInt16(cluster).Byte(from).Byte(to).UInt16(0x0100).UInt16(group).Byte(0x70);
        if (Version >= 14) w.UInt16(sender).UInt(0, 8).Byte(0xFF).Byte(0xFF).Byte(200).Byte(unchecked((byte)-61)).UInt32(6);
        else w.Byte(200).Byte(unchecked((byte)-61)).UInt16(sender).Byte(0xFF).Byte(0xFF);
        w.Byte((byte)data.Length).Bytes(data);
    });

    public void Join(ushort node, ulong address, byte what, byte decision) =>
        Tell(EzspId.TrustCenterJoin, w => w.UInt16(node).UInt(address, 8).Byte(what).Byte(decision).UInt16(0));
}
