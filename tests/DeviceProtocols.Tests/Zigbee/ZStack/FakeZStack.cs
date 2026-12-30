using System.Buffers.Binary;
using System.Threading.Channels;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Zigbee.ZStack;

/// <summary>
/// A stick with Z-Stack at the level of bytes, with its memory. The memory it starts with is that of real sticks, from the tests of zigbee-herdsman.
/// </summary>
internal sealed class FakeZStack : IByteTransport
{
    public const byte V12 = 0, V3x0 = 1, V30x = 2;
    private const byte Sys = 1, Af = 4, Zdo = 5, Sapi = 6, Util = 7, Cnf = 15;

    private readonly Channel<byte[]> _toHost = Channel.CreateUnbounded<byte[]>();
    private readonly MtParser _parser = new();
    private readonly Lock _gate = new();
    private readonly byte[] _nib;
    private byte[] _rest = [];
    private uint _channels;

    public FakeZStack(string memory = "3.x.0", uint revision = 20240710)
    {
        var v = ZStackVectors.Restore(memory);
        Product = (byte)v["product"]!;
        Revision = revision;
        Items = ZStackVectors.Items(v["before"]!);
        Tables = ZStackVectors.Tables(v["before"]!);
        _nib = Items[33];
        Items.Remove(33);
    }

    public string Name => "fake";
    public bool IsOpen { get; private set; }

    public byte Product { get; set; }
    public uint? Revision { get; set; }
    public Dictionary<ushort, byte[]> Items { get; }
    public Dictionary<(ushort Table, ushort Index), byte[]> Tables { get; }

    /// <summary>Every request, as herdsman would write it.</summary>
    public List<byte[]> Requests { get; } = [];
    /// <summary>What the next messages come to; 0 when it is empty. Null: nothing is confirmed.</summary>
    public Queue<byte?> Confirmations { get; } = new();
    /// <summary>What the next requests to device objects are answered with at once.</summary>
    public Queue<byte> ZdoStatuses { get; } = new();
    /// <summary>The number of the network that is made, when it is not the wanted one.</summary>
    public ushort? OtherPanId { get; set; }
    /// <summary>The short address that a device has when it is asked for.</summary>
    public ushort? NodeNow { get; set; }
    /// <summary>How the stick sees a device; 255 when it does not know it.</summary>
    public byte Relation { get; set; } = 1;
    /// <summary>A long message that waits to be fetched.</summary>
    public byte[] LongMessage { get; set; } = [];
    /// <summary>Whether it waits in its bootloader.</summary>
    public bool InBootloader { get; set; }
    /// <summary>Commands it does not know.</summary>
    public HashSet<(byte, byte)> Unknown { get; } = [];
    /// <summary>Commands it says nothing to.</summary>
    public HashSet<(byte, byte)> Silent { get; } = [];
    public bool Runs { get; set; }
    public List<byte> Endpoints { get; } = [];
    public int Resets { get; private set; }

    public Task<Result> OpenAsync(CancellationToken cancellationToken = default) { IsOpen = true; return Task.FromResult(Result.Success()); }
    public Task CloseAsync() { IsOpen = false; _toHost.Writer.TryComplete(); return Task.CompletedTask; }
    public async ValueTask DisposeAsync() => await CloseAsync();

    /// <summary>Pulls it out.</summary>
    public void Unplug() => _toHost.Writer.TryComplete();

    public void Send(params byte[] bytes) => _toHost.Writer.TryWrite(bytes);
    public void Tell(byte system, byte command, params byte[] data) => Send(new MtFrame(MtType.Event, (MtSystem)system, command, data).ToBytes());

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_rest.Length == 0)
        {
            if (!await _toHost.Reader.WaitToReadAsync(cancellationToken) || !_toHost.Reader.TryRead(out var next)) return 0;
            _rest = next;
        }
        var count = Math.Min(buffer.Length, _rest.Length);
        _rest.AsMemory(0, count).CopyTo(buffer);
        _rest = _rest[count..];
        return count;
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (InBootloader) { if (data.Span.SequenceEqual((byte[])[0xEF])) InBootloader = false; return ValueTask.CompletedTask; }
            foreach (var f in _parser.Push(data.Span))
            {
                Requests.Add(f.ToBytes());
                Answer(f, (byte)f.System, f.Command, f.Data);
            }
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>The requests with a command, without the frame around them.</summary>
    public List<byte[]> Sent(byte system, byte command)
    {
        lock (_gate) return [.. Requests.Where(r => r[2] == (0x20 | system) && r[3] == command).Select(r => r[4..^1])];
    }

    private static ushort U16(byte[] d, int at) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at));
    private static byte[] B16(int v) => [(byte)v, (byte)(v >> 8)];
    private byte[] Address => Items.GetValueOrDefault((ushort)1) ?? Convert.FromHexString("779fd609004b1200");
    private bool IsAligned => _nib.Length == 116;
    private int PanAt => IsAligned ? 36 : 33;
    private int ChannelAt => IsAligned ? 24 : 22;

    private void Answer(MtFrame f, byte system, byte command, byte[] d)
    {
        void Say(params byte[] data) => Send(new MtFrame(MtType.Answer, f.System, command, data).ToBytes());
        if (Silent.Contains((system, command))) return;
        if (Unknown.Contains((system, command))) { Send(new MtFrame(MtType.Answer, 0, 0, [2, (byte)(0x20 | system), command]).ToBytes()); return; }
        switch (system, command)
        {
            case (Sys, 0x00): // reset
                Resets++;
                if (Items.GetValueOrDefault((ushort)3) is [3]) Items.Remove(33);
                Runs = false;
                Endpoints.Clear();
                Tell(Sys, 0x80, 0, 2, Product, 2, 7, 1);
                break;
            case (Sys, 0x01): Say(0x59, 0x06); break;
            case (Sys, 0x02): Say([2, Product, 2, 7, 1, .. Revision is { } r ? BitConverter.GetBytes(r) : []]); break;
            case (Sys, 0x04): Say(Address); break;
            case (Sys, 0x07): Items[U16(d, 0)] = [.. d[5..], .. new byte[U16(d, 2) - d[4]]]; Say(9); break;
            case (Sys, 0x0F): Say(d[1]); break;
            case (Sys, 0x12): Say(Items.Remove(U16(d, 0)) ? (byte)0 : (byte)9); break;
            case (Sys, 0x13): Say(B16(Items.GetValueOrDefault(U16(d, 0))?.Length ?? 0)); break;
            case (Sys, 0x1C):
                var part = Items[U16(d, 0)].Skip(U16(d, 2)).Take(100).ToArray(); // never all of a long one at once
                Say([0, (byte)part.Length, .. part]);
                break;
            case (Sys, 0x1D):
                if (Items[U16(d, 0)] is var item && U16(d, 2) + d.Length - 6 > item.Length) { Say(0x0A); break; }
                d.AsSpan(6).CopyTo(item.AsSpan(U16(d, 2)));
                Say(0);
                break;
            case (Sys, 0x30): Tables[(U16(d, 1), U16(d, 3))] = new byte[U16(d, 5)]; Say(0); break;
            case (Sys, 0x32): Say((byte)(Tables.GetValueOrDefault((U16(d, 1), U16(d, 3)))?.Length ?? 0)); break;
            case (Sys, 0x33): var entry = Tables[(U16(d, 1), U16(d, 3))]; Say([0, (byte)entry.Length, .. entry]); break;
            case (Sys, 0x34): d.AsSpan(8).CopyTo(Tables[(U16(d, 1), U16(d, 3))].AsSpan(U16(d, 5))); Say(0); break;

            case (Sapi, 0x04): Say([0, d[0], (byte)Items[d[0]].Length, .. Items[d[0]]]); break;
            case (Sapi, 0x05): Items[d[0]] = d[2..]; Say(0); break;

            case (Util, 0x00): Say([0, .. Address, 0, 0, 7, Runs ? (byte)9 : (byte)0, 0]); break;
            case (Util, 0x4A): Say([.. Relation == 255 ? B16(0xFFFE) : d[8..10], 0, 0, Relation, 0, 0]); break;
            case (Util, 0x0A or 0x63 or 0x64): Say(0); break;

            case (Cnf, 0x08): if (d[0] == 1) _channels = BitConverter.ToUInt32(d, 1); Say(0); break;
            case (Cnf, 0x05): Say(0); Make(); break;
            case (Cnf, 0x04): Say(0); break;

            case (Zdo, 0x40):
                Say(Items.ContainsKey(33) ? (byte)0 : (byte)1);
                if (Items.ContainsKey(33)) { Runs = true; Tell(Zdo, 0xC0, 8); Tell(Zdo, 0xC0, 9); }
                else { _channels = BitConverter.ToUInt32(Items[132]); Make(); }
                break;
            case (Zdo, 0x45 or 0x4B): Say(0); break;
            case (Zdo, 0x4A): Say(1); break;
            case (Zdo, 0x50): Say([0, 0, 9, .. Items[33].AsSpan(PanAt, 2), 0, 0, .. new byte[16], Items[33][ChannelAt]]); break;
            case (Zdo, _):
                var status = ZdoStatuses.TryDequeue(out var s) ? s : (byte)0;
                Say(status);
                if (status != 0) break;
                if (command == 0x05 && U16(d, 0) == 0) Tell(Zdo, 0x85, [0, 0, 0, 0, 0, (byte)Endpoints.Count, .. Endpoints]);
                if (command == 0x36) Tell(Zdo, 0xB6, d[1], d[2], 0);
                if (command == 0x00 && NodeNow is { } now) Tell(Zdo, 0x80, [0, .. d[..8], .. B16(now), 0, 0]);
                break;

            case (Af, 0x00): Endpoints.Add(d[0]); Say(0); break;
            case (Af, 0x01 or 0x02):
                Say(0);
                var confirmation = Confirmations.TryDequeue(out var c) ? c : 0;
                if (confirmation is { } sent && !(command == 0x02 && d[0] == 2)) Tell(Af, 0x80, sent, 1, command == 0x01 ? d[6] : d[15]);
                break;
            case (Af, 0x12):
                var piece = LongMessage.Skip(U16(d, 4)).Take(d[6]).ToArray();
                Say([0, (byte)piece.Length, .. piece]);
                break;
            default: Send(new MtFrame(MtType.Answer, 0, 0, [2, (byte)(0x20 | system), command]).ToBytes()); break;
        }
    }

    // The network with the settings that were written, as the firmware would make it.
    private void Make()
    {
        var nib = _nib.ToArray();
        B16(OtherPanId ?? U16(Items[131], 0)).CopyTo(nib, PanAt);
        nib[ChannelAt] = (byte)System.Numerics.BitOperations.Log2(_channels);
        Items[45].CopyTo(nib, IsAligned ? 57 : 53);
        Items[33] = nib;
        byte[] key = [0, .. Items[98]];
        if (Product != V12) Items[58] = Items[59] = IsAligned ? [.. key, 0] : key;
        Runs = true;
        Tell(Zdo, 0xC0, 8);
        Tell(Zdo, 0xC0, 9);
    }
}
