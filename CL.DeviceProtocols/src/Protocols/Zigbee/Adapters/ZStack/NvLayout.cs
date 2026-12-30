using System.Buffers.Binary;
using CL.DeviceProtocols.Protocols.Zigbee.Core;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;

/// <summary>
/// How a structure lies in the memory of the stick. An 8 bit chip (CC2530, CC2531) has its fields one after the other; on the others numbers of two and four bytes begin at
/// an even place. Here it is always worked with the first form.
/// </summary>
/// <remarks>Ported from zigbee-herdsman <c>adapter/z-stack/structs</c>; the structures are those of the SDK of Texas Instruments.</remarks>
internal sealed class NvLayout
{
    private readonly int[] _fields;
    private readonly byte _filler;
    private readonly byte[] _empty;

    /// <summary>Creates a layout.</summary>
    /// <param name="fields">The sizes: 1, 2 and 4 for numbers, a negative one for that many single bytes.</param>
    /// <param name="filler">What is between the fields.</param>
    /// <param name="empty">An entry of a table that is not in use, or null for zeros.</param>
    private NvLayout(int[] fields, byte filler = 0, byte[]? empty = null)
    {
        _fields = fields;
        _filler = filler;
        Packed = fields.Sum(Math.Abs);
        var end = Place(fields).Last();
        Aligned = end + end % 2;
        _empty = empty ?? new byte[Packed];
    }

    public int Packed { get; }

    public int Aligned { get; }

    // The place of every field, and the end.
    private static IEnumerable<int> Place(int[] fields)
    {
        var at = 0;
        foreach (var f in fields)
        {
            if (f > 1) at += at % 2;
            yield return at;
            at += Math.Abs(f);
        }
        yield return at;
    }

    /// <summary>A new one that is not in use.</summary>
    public byte[] New() => [.. _empty];

    /// <summary>What was read, without fillers. The length tells which form it has.</summary>
    public byte[] Unpack(ReadOnlySpan<byte> raw)
    {
        if (raw.Length == Packed) return raw.ToArray();
        if (raw.Length != Aligned) throw new ZigbeeFormatException($"A structure in the memory of the stick has {raw.Length} bytes instead of {Packed} or {Aligned}.");
        var packed = new byte[Packed];
        var to = 0;
        foreach (var (size, at) in _fields.Zip(Place(_fields)))
        {
            raw.Slice(at, Math.Abs(size)).CopyTo(packed.AsSpan(to));
            to += Math.Abs(size);
        }
        return packed;
    }

    /// <summary>As the stick has it.</summary>
    public byte[] Pack(byte[] packed, bool aligned)
    {
        if (!aligned) return packed;
        var raw = new byte[Aligned];
        raw.AsSpan().Fill(_filler);
        var from = 0;
        foreach (var (size, at) in _fields.Zip(Place(_fields)))
        {
            packed.AsSpan(from, Math.Abs(size)).CopyTo(raw.AsSpan(at));
            from += Math.Abs(size);
        }
        return raw;
    }

    /// <summary>The entries of a table that is stored in one piece.</summary>
    public List<byte[]> UnpackTable(ReadOnlySpan<byte> raw, bool aligned)
    {
        var size = aligned ? Aligned : Packed;
        if (raw.Length % size != 0) throw new ZigbeeFormatException($"A table in the memory of the stick has {raw.Length} bytes, and that is no multiple of {size}.");
        List<byte[]> all = [];
        for (var at = 0; at < raw.Length; at += size) all.Add(Unpack(raw.Slice(at, size)));
        return all;
    }

    public byte[] PackTable(IEnumerable<byte[]> entries, bool aligned) => [.. entries.SelectMany(e => Pack(e, aligned))];

    // ── The structures ──────────────────────────────────────────────────────

    /// <summary>The state of the network (NIB).</summary>
    public static NvLayout Network { get; } = new([.. Enumerable.Repeat(1, 15), 2, 1, 1, 1, 2, 1, 2, -8, 2, 1, 4, 1, 1, 1, 1, 4, 4, 1, -8, 1, -17, -17, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 1]);
    /// <summary>The number of the network key, and the key.</summary>
    public static NvLayout KeyInfo { get; } = new([1, -16]);
    /// <summary>A device with its short address (address manager).</summary>
    public static NvLayout Address { get; } = new([1, 2, -8], 0xFF);
    /// <summary>A frame counter of a network.</summary>
    public static NvLayout FrameCounter { get; } = new([4, -8]);
    /// <summary>Which entry of <see cref="LinkKey"/> belongs to which of <see cref="Address"/> (security manager).</summary>
    public static NvLayout KeyOwner { get; } = new([2, 2, 1], 0, [0xFE, 0xFF, 0, 0, 0]);
    /// <summary>The own key of a device.</summary>
    public static NvLayout LinkKey { get; } = new([-16, 4, 4]);
    /// <summary>A device whose key is made from the seed.</summary>
    public static NvLayout SeedKey { get; } = new([4, 4, -8, 1, 1, 1]);
}

/// <summary>The fields in use of the structures.</summary>
internal static class NvFields
{
    // ── The network ─────────────────────────────────────────────────────────

    private const int SecurityLevelAt = 12, ChannelAt = 22, PanIdAt = 33, ChannelsAt = 36, ExtendedPanIdAt = 53, UpdateIdAt = 109;

    public static byte SecurityLevel(byte[] nib) => nib[SecurityLevelAt];
    public static StoredNetwork Network(byte[] nib) => new(U16(nib, PanIdAt), Ieee(nib, ExtendedPanIdAt), nib[ChannelAt], nib[UpdateIdAt]);

    /// <summary>Whether it runs or ran: a stick that is empty or not done yet has no number or channel.</summary>
    public static bool IsThere(byte[]? nib) => nib is not null && U16(nib, PanIdAt) != 0xFFFF && nib[ChannelAt] is >= ZigbeeIds.FirstChannel and <= ZigbeeIds.LastChannel;

    public static void SetNetwork(byte[] nib, CoordinatorBackup b)
    {
        Put16(nib, PanIdAt, b.PanId);
        Put32(nib, ChannelsAt, 1u << b.Channel);
        nib[ChannelAt] = (byte)b.Channel;
        Put(nib, ExtendedPanIdAt, b.ExtendedPanId);
        nib[SecurityLevelAt] = b.SecurityLevel;
        nib[UpdateIdAt] = b.UpdateId;
    }

    // ── Entries of tables ───────────────────────────────────────────────────

    public const byte Child = 1, Secured = 2;

    public static (byte Use, ushort Node, IeeeAddress Device) Address(byte[] e) => (e[0], U16(e, 1), Ieee(e, 3));
    public static byte[] NewAddress(byte use, ushort node, IeeeAddress device) { var e = NvLayout.Address.New(); e[0] = use; Put16(e, 1, node); Put(e, 3, device); return e; }
    public static bool IsUsedAddress(byte[] e) => e[0] != 0 && Ieee(e, 3).IsKnown;

    public static (uint Count, IeeeAddress Network) Counter(byte[] e) => (U32(e, 0), Ieee(e, 4));
    public static byte[] NewCounter(uint count, IeeeAddress network) { var e = NvLayout.FrameCounter.New(); Put32(e, 0, count); Put(e, 4, network); return e; }

    public static (ushort Address, ushort Key) Owner(byte[] e) => (U16(e, 0), U16(e, 2));
    public static byte[] NewOwner(ushort address, ushort key) { var e = NvLayout.KeyOwner.New(); Put16(e, 0, address); Put16(e, 2, key); e[4] = 1; return e; } // 1: authenticated
    public static bool IsUsedOwner(byte[] e) => U16(e, 0) is not (0xFFFE or 0xFFFF) && !(U16(e, 0) == 0 && e[4] == 0);

    public static (byte[] Key, uint Sent, uint Received) Key(byte[] e) => (e[..16], U32(e, 16), U32(e, 20));
    public static byte[] NewKey(byte[] key, uint sent, uint received) { var e = NvLayout.LinkKey.New(); key.CopyTo(e, 0); Put32(e, 16, sent); Put32(e, 20, received); return e; }
    public static bool IsUsedKey(byte[] e) => e.AsSpan(0, 16).ContainsAnyExcept((byte)0);

    public static (uint Sent, uint Received, IeeeAddress Device, byte Shift) Seeded(byte[] e) => (U32(e, 0), U32(e, 4), Ieee(e, 8), e[18]);
    public static byte[] NewSeeded(uint sent, uint received, IeeeAddress device, byte shift)
    {
        var e = NvLayout.SeedKey.New();
        Put32(e, 0, sent);
        Put32(e, 4, received);
        Put(e, 8, device);
        e[16] = 2; // the key was confirmed by the device
        e[18] = shift;
        return e;
    }

    // ── Keys that are made from the seed ────────────────────────────────────

    /// <summary>The key of a device: the seed, turned by some bytes, and mixed with its address.</summary>
    public static byte[] KeyFromSeed(byte[] seed, byte shift, IeeeAddress device)
    {
        var address = device.ToWire();
        var key = new byte[16];
        for (var i = 0; i < 16; i++) key[i] = (byte)(seed[(i + shift) % 16] ^ address[i % 8]);
        return key;
    }

    /// <summary>By how many bytes the seed was turned to make a key, or null when the key was not made from it.</summary>
    public static byte? ShiftOf(byte[] key, byte[] seed, IeeeAddress device)
    {
        for (byte shift = 0; shift < 16; shift++) if (KeyFromSeed(seed, shift, device).AsSpan().SequenceEqual(key)) return shift;
        return null;
    }

    private static ushort U16(byte[] e, int at) => BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(at));
    private static uint U32(byte[] e, int at) => BinaryPrimitives.ReadUInt32LittleEndian(e.AsSpan(at));
    private static IeeeAddress Ieee(byte[] e, int at) => IeeeAddress.FromWire(e.AsSpan(at, 8));
    private static void Put16(byte[] e, int at, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(at), v);
    private static void Put32(byte[] e, int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(at), v);
    private static void Put(byte[] e, int at, IeeeAddress v) => v.ToWire().CopyTo(e, at);
}
