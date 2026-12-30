using System.Buffers.Binary;
using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;

namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

// File IDs of the NVM3 file system and the content of the files.
// Ported from zwave-js nvmedit/src/lib/nvm3/files/*.ts.
internal static class Nvm3Files
{
    public const int MaxProtocolFileFormat = 5;

    // ── Application files ───────────────────────────────────────────────────
    public const int ApplicationType = 102;
    public const int ApplicationCCs = 103;
    public const int ApplicationRfConfig = 104;
    public const int ApplicationData = 200;
    public const int ApplicationName = 0x4100C;
    // The 800 series has another ID for the application version, which also tells it apart from the 700 series.
    public const int ApplicationVersion800 = 0x41000;
    public const int ApplicationVersion = 0x51000;

    // ── Protocol files ──────────────────────────────────────────────────────
    public const int ProtocolVersion = 0x50000;
    public const int PreferredRepeaters = 0x50002;
    public const int SucUpdateEntriesV0 = 0x50003;
    public const int ControllerInfo = 0x50004;
    public const int NodeList = 0x50005;
    public const int AppRouteLock = 0x50006;
    public const int RouteSlaveSuc = 0x50007;
    public const int SucPendingUpdate = 0x50008;
    public const int VirtualNodes = 0x50009;
    public const int PendingDiscovery = 0x5000A;
    public const int RouteCacheExists = 0x5000B;
    public const int LongRangeNodeList = 0x5000C;

    // One node per file (format 0), then several nodes per file.
    private const int NodeInfoV0Base = 0x50100;
    private const int NodeInfoV1Base = 0x50200;
    private const int NodeInfosPerFileV1 = 4;
    private const int RouteCacheV0Base = 0x50400;
    private const int LongRangeNodeInfoBase = 0x50800;
    private const int LongRangeNodeInfosPerFile = 50;
    private const int RouteCacheV1Base = 0x51400;
    private const int RouteCachesPerFileV1 = 8;
    private const int RouteCacheSize = 2 * NvmEntries.RouteSize;
    private const int SucUpdateEntriesV5Base = 0x54000;
    public const int SucUpdatesPerFileV5 = 8;
    public const int SucUpdateFilesV5 = NvmEntries.SucMaxUpdates / SucUpdatesPerFileV5;

    public const int FirstLongRangeNodeId = 256;
    private const int MaxLongRangeNodes = 4000;
    // The Long Range node list has 128 bytes, so it only reaches this node ID.
    private const int MaxListedLongRangeNodeId = 1279;

    // True for application files, false for protocol files, null for IDs that are not known.
    public static bool? IsApplicationFile(int id) => id switch
    {
        ApplicationType or ApplicationCCs or ApplicationRfConfig or ApplicationData or ApplicationName
            or ApplicationVersion800 or ApplicationVersion => true,
        ProtocolVersion or (>= PreferredRepeaters and <= LongRangeNodeList) => false,
        >= NodeInfoV0Base and < NodeInfoV0Base + NvmEntries.MaxNodes => false,
        >= NodeInfoV1Base and < NodeInfoV1Base + NvmEntries.MaxNodes / NodeInfosPerFileV1 => false,
        >= RouteCacheV0Base and < RouteCacheV0Base + NvmEntries.MaxNodes => false,
        >= RouteCacheV1Base and < RouteCacheV1Base + NvmEntries.MaxNodes / RouteCachesPerFileV1 => false,
        >= LongRangeNodeInfoBase and < LongRangeNodeInfoBase + MaxLongRangeNodes / LongRangeNodeInfosPerFile => false,
        >= SucUpdateEntriesV5Base and < SucUpdateEntriesV5Base + SucUpdateFilesV5 => false,
        _ => null,
    };

    public static int NodeInfoFileV0(int nodeId) => NodeInfoV0Base + nodeId - 1;
    public static int NodeInfoFileV1(int nodeId) => NodeInfoV1Base + (nodeId - 1) / NodeInfosPerFileV1;
    public static int RouteCacheFileV0(int nodeId) => RouteCacheV0Base + nodeId - 1;
    public static int RouteCacheFileV1(int nodeId) => RouteCacheV1Base + (nodeId - 1) / RouteCachesPerFileV1;
    public static int LongRangeNodeInfoFile(int nodeId) => LongRangeNodeInfoBase + (nodeId - FirstLongRangeNodeId) / LongRangeNodeInfosPerFile;
    public static int SucUpdateEntriesFileV5(int part) => SucUpdateEntriesV5Base + part;

    // ── Node lists ──────────────────────────────────────────────────────────

    public static List<int> ParseNodeMask(byte[] data) => BitMask.Parse(data);
    public static byte[] EncodeNodeMask(IEnumerable<int> nodeIds) => BitMask.Encode(nodeIds, NvmEntries.MaxNodes);
    public static List<int> ParseLongRangeNodeMask(byte[] data) => BitMask.Parse(data, FirstLongRangeNodeId);
    public static byte[] EncodeLongRangeNodeMask(IEnumerable<int> nodeIds) => BitMask.Encode(nodeIds, MaxListedLongRangeNodeId, FirstLongRangeNodeId);

    // ── Several nodes in one file, by node ID ───────────────────────────────

    public static SortedDictionary<int, NvmNodeInfo> ParseNodeInfosV1(int fileId, byte[]? data) =>
        ParseSlots(data, (fileId - NodeInfoV1Base) * NodeInfosPerFileV1 + 1, NodeInfosPerFileV1, NvmEntries.NodeInfoSize,
            static d => NvmEntries.ParseNodeInfo(d));

    public static byte[] EncodeNodeInfosV1(int fileId, SortedDictionary<int, NvmNodeInfo> infos) =>
        EncodeSlots(infos, (fileId - NodeInfoV1Base) * NodeInfosPerFileV1 + 1, NodeInfosPerFileV1, NvmEntries.NodeInfoSize, NvmEntries.EncodeNodeInfo);

    // zwave-js compares the empty slots of this file with a value of another length, so it never finds one and writes
    // 1F FF FF over them when it changes the file. Here they stay empty.
    public static SortedDictionary<int, NvmDeviceInfo> ParseLongRangeNodeInfos(int fileId, byte[]? data) =>
        ParseSlots(data, (fileId - LongRangeNodeInfoBase) * LongRangeNodeInfosPerFile + FirstLongRangeNodeId, LongRangeNodeInfosPerFile,
            NvmEntries.LongRangeNodeInfoSize, static d => NvmEntries.ParseLongRangeNodeInfo(d));

    public static byte[] EncodeLongRangeNodeInfos(int fileId, SortedDictionary<int, NvmDeviceInfo> infos) =>
        EncodeSlots(infos, (fileId - LongRangeNodeInfoBase) * LongRangeNodeInfosPerFile + FirstLongRangeNodeId, LongRangeNodeInfosPerFile,
            NvmEntries.LongRangeNodeInfoSize, NvmEntries.EncodeLongRangeNodeInfo);

    public static NvmRoutes ParseRoutes(ReadOnlySpan<byte> data)
    {
        NvmEntries.Require(data, RouteCacheSize, "route cache");
        return new NvmRoutes(NvmEntries.ParseRoute(data), NvmEntries.ParseRoute(data[NvmEntries.RouteSize..]));
    }

    public static byte[] EncodeRoutes(NvmRoutes routes) =>
        [.. NvmEntries.EncodeRoute(routes.LastWorking), .. NvmEntries.EncodeRoute(routes.NextToLastWorking)];

    public static SortedDictionary<int, NvmRoutes> ParseRoutesV1(int fileId, byte[]? data) =>
        ParseSlots(data, (fileId - RouteCacheV1Base) * RouteCachesPerFileV1 + 1, RouteCachesPerFileV1, RouteCacheSize, static d => ParseRoutes(d));

    public static byte[] EncodeRoutesV1(int fileId, SortedDictionary<int, NvmRoutes> routes) =>
        EncodeSlots(routes, (fileId - RouteCacheV1Base) * RouteCachesPerFileV1 + 1, RouteCachesPerFileV1, RouteCacheSize, EncodeRoutes);

    private delegate T SlotParser<T>(ReadOnlySpan<byte> data);

    // Slots filled with 0xFF are empty.
    private static SortedDictionary<int, T> ParseSlots<T>(byte[]? data, int firstNodeId, int count, int size, SlotParser<T> parse)
    {
        SortedDictionary<int, T> ret = [];
        if (data is null) return ret;
        NvmEntries.Require(data, count * size, "node file");
        for (var i = 0; i < count; i++)
        {
            var slot = data.AsSpan(i * size, size);
            if (!NvmEntries.IsFilledWith(slot, 0xFF)) ret[firstNodeId + i] = parse(slot);
        }
        return ret;
    }

    private static byte[] EncodeSlots<T>(SortedDictionary<int, T> items, int firstNodeId, int count, int size, Func<T, byte[]> encode)
    {
        var ret = new byte[count * size];
        ret.AsSpan().Fill(0xFF);
        foreach (var (nodeId, item) in items) encode(item).CopyTo(ret, (nodeId - firstNodeId) * size);
        return ret;
    }

    // ── SUC update entries ──────────────────────────────────────────────────

    public static byte[] EncodeSucUpdateEntries(IEnumerable<NvmSucUpdateEntry> entries, int count, byte fill)
    {
        var ret = new byte[count * NvmEntries.SucUpdateEntrySize];
        ret.AsSpan().Fill(fill);
        var i = 0;
        foreach (var entry in entries.Take(count)) NvmEntries.EncodeSucUpdateEntry(entry).CopyTo(ret, i++ * NvmEntries.SucUpdateEntrySize);
        return ret;
    }

    // ── Application name ────────────────────────────────────────────────────

    // Zero-terminated, 30 bytes.
    public static string ParseName(byte[] data)
    {
        var text = Encoding.UTF8.GetString(data);
        var end = text.IndexOf('\0', StringComparison.Ordinal);
        return end < 0 ? text : text[..end];
    }

    public static byte[] EncodeName(string name)
    {
        var ret = new byte[30];
        var bytes = Encoding.UTF8.GetBytes(name);
        bytes.AsSpan(0, Math.Min(bytes.Length, ret.Length)).CopyTo(ret);
        return ret;
    }
}

// Protocol and application version files.
internal sealed record Nvm3Version(byte Format, byte Major, byte Minor, byte Patch)
{
    public string Text => $"{Major}.{Minor}.{Patch}";

    public static Nvm3Version Parse(byte[] data)
    {
        NvmEntries.Require(data, 4, "version file");
        return new Nvm3Version(data[3], data[2], data[1], data[0]);
    }

    public static Nvm3Version From(int format, Version version) => new(NvmEntries.ToByte(format, "file format"),
        NvmEntries.ToByte(version.Major, "version"), NvmEntries.ToByte(version.Minor, "version"), NvmEntries.ToByte(version.Build, "version"));

    public byte[] Encode() => [Patch, Minor, Major, Format];
}

internal sealed record Nvm3ApplicationType(bool IsListening, bool OptionalFunctionality, byte GenericDeviceClass, byte SpecificDeviceClass)
{
    public static Nvm3ApplicationType Parse(byte[] data)
    {
        NvmEntries.Require(data, 3, "application type file");
        return new Nvm3ApplicationType((data[0] & 1) != 0, (data[0] & 2) != 0, data[1], data[2]);
    }

    public byte[] Encode() => [(byte)((IsListening ? 1 : 0) | (OptionalFunctionality ? 2 : 0)), GenericDeviceClass, SpecificDeviceClass];
}

internal static class Nvm3ApplicationCCs
{
    private const int MaxCCs = 35;

    public static NvmCommandClasses Parse(byte[] data)
    {
        return new NvmCommandClasses
        {
            IncludedInsecurely = List(0),
            IncludedSecurelyInsecure = List(1),
            IncludedSecurelySecure = List(2),
        };

        List<CommandClasses> List(int index)
        {
            var offset = index * (1 + MaxCCs);
            if (offset >= data.Length) return [];
            var count = Math.Min(data[offset], data.Length - offset - 1);
            return [.. data.Skip(offset + 1).Take(count).Select(b => (CommandClasses)b)];
        }
    }

    public static byte[] Encode(NvmCommandClasses ccs)
    {
        var ret = new byte[3 * (1 + MaxCCs)];
        var offset = 0;
        foreach (var list in (IReadOnlyList<CommandClasses>[])[ccs.IncludedInsecurely, ccs.IncludedSecurelyInsecure, ccs.IncludedSecurelySecure])
        {
            if (list.Count > MaxCCs) throw new NvmException(NvmFault.InvalidModel, $"The controller can list at most {MaxCCs} command classes, not {list.Count}.");
            ret[offset] = (byte)list.Count;
            for (var i = 0; i < list.Count; i++) ret[offset + 1 + i] = NvmEntries.ToByte((int)list[i], "command class");
            offset += 1 + MaxCCs;
        }
        return ret;
    }
}

internal static class Nvm3RfConfig
{
    private static readonly Version WithPti = new(7, 15, 3);
    private static readonly Version WithWidePower = new(7, 18, 1);
    private static readonly Version WithNodeIdType = new(7, 21, 0);

    // The length tells the form: 3 or 6 bytes with one byte per power level, 8 or 9 with two.
    public static NvmRfConfig Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length is 3 or 6)
        {
            var config = new NvmRfConfig { Region = (RFRegion)data[0], TxPower = (sbyte)data[1] / 10.0, Measured0dBm = (sbyte)data[2] / 10.0 };
            return data.Length == 3 ? config : config with { EnablePti = data[3], MaxTxPower = Power(data[4..]) };
        }
        if (data.Length is 8 or 9)
        {
            return new NvmRfConfig
            {
                Region = (RFRegion)data[0],
                TxPower = Power(data[1..]),
                Measured0dBm = Power(data[3..]),
                EnablePti = data[5],
                MaxTxPower = Power(data[6..]),
                NodeIdType = data.Length == 9 ? (NodeIdType)data[8] : null,
            };
        }
        throw new NvmException(NvmFault.NotSupported, $"The RF configuration file has an unsupported length ({data.Length} bytes).");

        static double Power(ReadOnlySpan<byte> d) => BinaryPrimitives.ReadInt16LittleEndian(d) / 10.0;
    }

    // The controller ignores the file unless its form matches the application version.
    public static byte[] Encode(NvmRfConfig config, Version applicationVersion)
    {
        if (applicationVersion < WithWidePower)
        {
            byte[] old = [(byte)config.Region, NarrowPower(config.TxPower), NarrowPower(config.Measured0dBm)];
            return applicationVersion < WithPti ? old : [.. old, config.EnablePti ?? 0, .. Power(config.MaxTxPower ?? 0)];
        }
        byte[] ret = [(byte)config.Region, .. Power(config.TxPower), .. Power(config.Measured0dBm), config.EnablePti ?? 0, .. Power(config.MaxTxPower ?? 0)];
        return applicationVersion < WithNodeIdType ? ret : [.. ret, (byte)(config.NodeIdType ?? NodeIdType.Short)];

        // zwave-js lets a value above 12.7 dBm wrap around to a negative one.
        static byte NarrowPower(double dBm) => (byte)(sbyte)Math.Clamp(Tenths(dBm), sbyte.MinValue, sbyte.MaxValue);

        static byte[] Power(double dBm)
        {
            var ret = new byte[2];
            BinaryPrimitives.WriteInt16LittleEndian(ret, (short)Math.Clamp(Tenths(dBm), short.MinValue, short.MaxValue));
            return ret;
        }

        static double Tenths(double dBm) => double.IsFinite(dBm) ? Math.Round(dBm * 10) : throw new NvmException(NvmFault.InvalidModel, "A power level is not a number.");
    }
}

internal sealed record Nvm3ControllerInfo
{
    private const int OldSize = 13;
    private const int LongRangeSize = 22;

    public uint HomeId { get; init; }
    public ushort NodeId { get; init; }
    public byte LastNodeId { get; init; }
    public ushort StaticControllerNodeId { get; init; }
    public byte SucLastIndex { get; init; }
    public byte ControllerConfiguration { get; init; }
    public byte MaxNodeId { get; init; }
    public byte ReservedId { get; init; }
    public byte SystemState { get; init; }
    // Only in the old form.
    public byte? SucAwarenessPushNeeded { get; init; }
    // Only in the form with Long Range; LastNodeIdLongRange decides which one is written.
    public ushort? LastNodeIdLongRange { get; init; }
    public ushort? MaxNodeIdLongRange { get; init; }
    public ushort? ReservedIdLongRange { get; init; }
    public byte? PrimaryLongRangeChannelId { get; init; }
    public byte? DcdcConfig { get; init; }

    public static Nvm3ControllerInfo Parse(byte[] data) => data.Length switch
    {
        OldSize => new Nvm3ControllerInfo
        {
            HomeId = BinaryPrimitives.ReadUInt32BigEndian(data),
            NodeId = data[4],
            LastNodeId = data[5],
            StaticControllerNodeId = data[6],
            SucLastIndex = data[7],
            ControllerConfiguration = data[8],
            SucAwarenessPushNeeded = data[9],
            MaxNodeId = data[10],
            ReservedId = data[11],
            SystemState = data[12],
        },
        LongRangeSize => new Nvm3ControllerInfo
        {
            HomeId = BinaryPrimitives.ReadUInt32BigEndian(data),
            NodeId = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)),
            StaticControllerNodeId = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6)),
            LastNodeIdLongRange = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8)),
            LastNodeId = data[10],
            SucLastIndex = data[11],
            MaxNodeIdLongRange = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12)),
            MaxNodeId = data[14],
            ControllerConfiguration = data[15],
            ReservedIdLongRange = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(16)),
            ReservedId = data[18],
            SystemState = data[19],
            PrimaryLongRangeChannelId = data[20],
            DcdcConfig = data[21],
        },
        _ => throw new NvmException(NvmFault.InvalidFormat, $"The controller information file has an unsupported length ({data.Length} bytes)."),
    };

    public byte[] Encode()
    {
        if (LastNodeIdLongRange is not { } lastLongRange)
        {
            var old = new byte[OldSize];
            BinaryPrimitives.WriteUInt32BigEndian(old, HomeId);
            old[4] = NvmEntries.ToByte(NodeId, "node ID");
            old[5] = LastNodeId;
            old[6] = NvmEntries.ToByte(StaticControllerNodeId, "SUC node ID");
            old[7] = SucLastIndex;
            old[8] = ControllerConfiguration;
            old[9] = SucAwarenessPushNeeded ?? 0;
            old[10] = MaxNodeId;
            old[11] = ReservedId;
            old[12] = SystemState;
            return old;
        }
        var ret = new byte[LongRangeSize];
        BinaryPrimitives.WriteUInt32BigEndian(ret, HomeId);
        BinaryPrimitives.WriteUInt16LittleEndian(ret.AsSpan(4), NodeId);
        BinaryPrimitives.WriteUInt16LittleEndian(ret.AsSpan(6), StaticControllerNodeId);
        BinaryPrimitives.WriteUInt16LittleEndian(ret.AsSpan(8), lastLongRange);
        ret[10] = LastNodeId;
        ret[11] = SucLastIndex;
        BinaryPrimitives.WriteUInt16LittleEndian(ret.AsSpan(12), MaxNodeIdLongRange ?? 0);
        ret[14] = MaxNodeId;
        ret[15] = ControllerConfiguration;
        BinaryPrimitives.WriteUInt16LittleEndian(ret.AsSpan(16), ReservedIdLongRange ?? 0);
        ret[18] = ReservedId;
        ret[19] = SystemState;
        ret[20] = PrimaryLongRangeChannelId ?? 0;
        ret[21] = DcdcConfig ?? 0;
        return ret;
    }
}
