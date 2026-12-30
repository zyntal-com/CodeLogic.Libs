using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;

/// <summary>The items in the memory of the stick that are used. The tables of Z-Stack 3.x.0 have numbers of their own.</summary>
/// <remarks>From zigbee-herdsman <c>adapter/z-stack/constants/common.ts</c>.</remarks>
internal static class NvItem
{
    public const ushort OwnAddress = 1, StartupOption = 3, Network = 33, AddressTable = 35, ExtendedPanId = 45, ActiveKeyInfo = 58, AlternateKeyInfo = 59, UseExtendedPanId = 71, KeyOwnerTable = 76,
        Configured3 = 96, PreconfiguredKey = 98, UsePreconfiguredKey = 99, FrameCounterTable = 117, NetworkKey = 130, PanId = 131, Channels = 132, LogicalType = 135, ZdoDirect = 143,
        KeySeed = 257, SeedKeyTable = 273, LinkKeyTable = 513, Configured12 = 3840;

    public const ushort ExAddressTable = 1, ExSeedKeyTable = 4, ExLinkKeyTable = 6, ExFrameCounterTable = 7;
}

/// <summary>Reads and writes the memory that the stick keeps without power. What is in it is never logged: it has the keys.</summary>
/// <remarks>Ported from zigbee-herdsman <c>adapter/z-stack/adapter/adapter-nv-memory.ts</c>.</remarks>
internal sealed class ZStackMemory(Znp znp)
{
    private const int MostWritten = 240;
    private const byte StackItems = 1;

    /// <summary>Whether numbers begin at an even place (see <see cref="NvLayout"/>).</summary>
    public bool IsAligned { get; private set; }

    /// <summary>Finds out how structures lie in the memory: an entry of the network key has 21 bytes without fillers, and 24 with them.</summary>
    /// <param name="otherwise">What to take when there is no such entry.</param>
    /// <param name="ct">Stops it.</param>
    public async Task InitializeAsync(bool otherwise, CancellationToken ct) => IsAligned = await LengthAsync(NvItem.NetworkKey, ct).ConfigureAwait(false) switch { 0 => otherwise, 21 => false, _ => true };

    // Now and then the stick leaves out an answer.
    private static async Task<byte[]> RetryAsync(Func<Task<byte[]>> request)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await request().ConfigureAwait(false); }
            catch (ZnpException ex) when (attempt < 3 && (ex.Error.Code is DeviceProtocolsErrors.Timeout or ZigbeeErrors.AdapterRefused)) { }
        }
    }

    private async Task<int> LengthAsync(ushort item, CancellationToken ct) =>
        new ZigbeeReader(await RetryAsync(() => znp.RequestAsync(MtSystem.Sys, Mt.SysItemLength, new ZigbeeWriter().UInt16(item).ToArray(), ct)).ConfigureAwait(false)).ReadUInt16();

    // The status and the length of the data come first.
    private static byte[] Value(byte[] answer)
    {
        var r = new ZigbeeReader(answer);
        r.Skip(1);
        return r.ReadBytes(r.ReadByte());
    }

    /// <summary>An item, or null when there is none.</summary>
    public async Task<byte[]?> ReadAsync(ushort item, CancellationToken ct)
    {
        var length = await LengthAsync(item, ct).ConfigureAwait(false);
        if (length == 0) return null;
        var all = new List<byte>(length);
        while (all.Count < length)
        {
            var part = Value(await RetryAsync(() => znp.CommandAsync(MtSystem.Sys, Mt.SysItemRead, new ZigbeeWriter().UInt16(item).UInt16((ushort)all.Count).ToArray(), ct)).ConfigureAwait(false));
            if (part.Length == 0) throw new ZigbeeFormatException($"The item {item} in the memory of the stick is shorter than it says.");
            all.AddRange(part);
        }
        return [.. all.Take(length)];
    }

    /// <summary>A structure without its fillers, or null when there is none.</summary>
    public async Task<byte[]?> ReadAsync(ushort item, NvLayout layout, CancellationToken ct) => await ReadAsync(item, ct).ConfigureAwait(false) is { } raw ? layout.Unpack(raw) : null;

    public async Task WriteAsync(ushort item, byte[] data, CancellationToken ct)
    {
        if (await LengthAsync(item, ct).ConfigureAwait(false) == 0)
        {
            var first = data.AsSpan(..Math.Min(data.Length, MostWritten)).ToArray();
            var made = await RetryAsync(() => znp.CommandAsync(MtSystem.Sys, Mt.SysItemInit,
                new ZigbeeWriter().UInt16(item).UInt16((ushort)data.Length).Byte((byte)first.Length).Bytes(first).ToArray(), ct, ZnpStatus.ItemCreated)).ConfigureAwait(false);
            if ((ZnpStatus)made[0] != ZnpStatus.ItemCreated) throw new ZnpException(Error.Conflict(ZigbeeErrors.AdapterRefused, $"The stick could not store the item {item}."));
        }
        for (var at = 0; at < data.Length; at += MostWritten)
        {
            var part = new ZigbeeWriter().UInt16(item).UInt16((ushort)at).UInt16((ushort)Math.Min(MostWritten, data.Length - at)).Bytes(data.AsSpan(at, Math.Min(MostWritten, data.Length - at))).ToArray();
            await RetryAsync(() => znp.CommandAsync(MtSystem.Sys, Mt.SysItemWrite, part, ct)).ConfigureAwait(false);
        }
    }

    /// <summary>Writes only what is different: the memory wears out.</summary>
    public async Task UpdateAsync(ushort item, byte[] data, CancellationToken ct)
    {
        if (await ReadAsync(item, ct).ConfigureAwait(false) is { } now && now.AsSpan().SequenceEqual(data)) return;
        await WriteAsync(item, data, ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(ushort item, CancellationToken ct)
    {
        var length = await LengthAsync(item, ct).ConfigureAwait(false);
        if (length == 0) return;
        await RetryAsync(() => znp.CommandAsync(MtSystem.Sys, Mt.SysItemDelete, new ZigbeeWriter().UInt16(item).UInt16((ushort)length).ToArray(), ct, ZnpStatus.ItemCreated)).ConfigureAwait(false);
    }

    // ── Tables with an item for each entry ──────────────────────────────────

    /// <summary>A table of Z-Stack 3.0.x: items with numbers in a row.</summary>
    public async Task<List<byte[]>> ReadRowAsync(ushort first, int most, NvLayout layout, CancellationToken ct)
    {
        List<byte[]> all = [];
        while (all.Count < most && await ReadAsync((ushort)(first + all.Count), layout, ct).ConfigureAwait(false) is { } entry) all.Add(entry);
        return all;
    }

    public async Task WriteRowAsync(ushort first, NvLayout layout, IReadOnlyList<byte[]> entries, CancellationToken ct)
    {
        for (var i = 0; i < entries.Count; i++) await WriteAsync((ushort)(first + i), layout.Pack(entries[i], IsAligned), ct).ConfigureAwait(false);
    }

    private static ZigbeeWriter Entry(ushort table, int index) => new ZigbeeWriter().Byte(StackItems).UInt16(table).UInt16((ushort)index);

    private async Task<byte> EntryLengthAsync(ushort table, int index, CancellationToken ct) =>
        new ZigbeeReader(await RetryAsync(() => znp.RequestAsync(MtSystem.Sys, Mt.SysNvLength, Entry(table, index).ToArray(), ct)).ConfigureAwait(false)).ReadByte();

    /// <summary>A table of Z-Stack 3.x.0. It ends where there is no entry any more.</summary>
    public async Task<List<byte[]>> ReadTableAsync(ushort table, NvLayout layout, CancellationToken ct)
    {
        List<byte[]> all = [];
        while (await EntryLengthAsync(table, all.Count, ct).ConfigureAwait(false) is > 0 and var length)
            all.Add(layout.Unpack(Value(await RetryAsync(() => znp.CommandAsync(MtSystem.Sys, Mt.SysNvRead, Entry(table, all.Count).UInt16(0).Byte(length).ToArray(), ct)).ConfigureAwait(false))));
        return all;
    }

    public async Task WriteTableAsync(ushort table, NvLayout layout, IReadOnlyList<byte[]> entries, CancellationToken ct)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            var data = layout.Pack(entries[i], IsAligned);
            var index = i;
            if (await EntryLengthAsync(table, index, ct).ConfigureAwait(false) == 0)
                await RetryAsync(() => znp.CommandAsync(MtSystem.Sys, Mt.SysNvCreate, Entry(table, index).UInt32((uint)data.Length).ToArray(), ct, ZnpStatus.ItemCreated)).ConfigureAwait(false);
            await RetryAsync(() => znp.CommandAsync(MtSystem.Sys, Mt.SysNvWrite, Entry(table, index).UInt16(0).Byte((byte)data.Length).Bytes(data).ToArray(), ct)).ConfigureAwait(false);
        }
    }
}
