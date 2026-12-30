using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

// The entries both series store in the same form: node masks, routes, SUC update entries and node information.
// Ported from zwave-js nvmedit/src/lib/common/{routeCache,sucUpdateEntry}.ts, nvm500/EntryParsers.ts and nvm3/files/NodeInfoFiles.ts.
internal static class NvmEntries
{
    public const int MaxNodes = NodeIds.MaxClassic;
    public const int NodeMaskSize = MaxNodes / 8;
    public const int RouteSize = Routes.MaxRepeaters + 1;
    public const int SucUpdateEntrySize = 2 + SucUpdateNodeParmMax;
    public const int SucMaxUpdates = 64;
    public const int DeviceInfoSize = 5;
    public const int NodeInfoSize = DeviceInfoSize + NodeMaskSize + 1;
    public const int LongRangeNodeInfoSize = 3;
    private const int SucUpdateNodeParmMax = 20;
    private const byte NoRoute = 0xFE;

    public static bool IsFilledWith(ReadOnlySpan<byte> data, byte value) => !data.ContainsAnyExcept(value);

    // ── Routes ──────────────────────────────────────────────────────────────

    public static NvmRoute ParseRoute(ReadOnlySpan<byte> data)
    {
        Require(data, RouteSize, "route");
        var conf = data[Routes.MaxRepeaters];
        List<int> repeaters = [];
        foreach (var id in data[..Routes.MaxRepeaters])
            if (id != 0) repeaters.Add(id);
        return new NvmRoute
        {
            Beaming = (conf & 0x60) switch
            {
                0x40 => FrequentListening.Every1000Ms,
                0x20 => FrequentListening.Every250Ms,
                _ => FrequentListening.No,
            },
            DataRate = (NvmRouteDataRate)(conf & 0b111),
            Repeaters = repeaters is [NoRoute, ..] ? null : repeaters,
        };
    }

    public static byte[] EncodeRoute(NvmRoute? route)
    {
        var ret = new byte[RouteSize];
        if (route is null) return ret;
        if (route.Repeaters is { } repeaters)
        {
            for (var i = 0; i < Routes.MaxRepeaters && i < repeaters.Count; i++)
                ret[i] = ToByte(repeaters[i], "repeater node ID");
        }
        else
        {
            ret[0] = NoRoute;
        }
        ret[^1] = (byte)(((byte)route.DataRate & 0b111) | route.Beaming switch
        {
            FrequentListening.Every1000Ms => 0x40,
            FrequentListening.Every250Ms => 0x20,
            _ => 0,
        });
        return ret;
    }

    // What the 700 series gets for a route that is not known.
    public static NvmRoute EmptyRoute { get; } = new() { DataRate = NvmRouteDataRate.Rate40k };

    // ── SUC update entries ──────────────────────────────────────────────────

    public static NvmSucUpdateEntry? ParseSucUpdateEntry(ReadOnlySpan<byte> data)
    {
        Require(data, SucUpdateEntrySize, "SUC update entry");
        data = data[..SucUpdateEntrySize];
        if (!data.ContainsAnyExcept((byte)0x00, (byte)0xFF)) return null;
        // The CC list ends at the first 0x00. The firmware leaves stale bytes after it.
        var ccs = data[2..];
        var length = 0;
        while (length < ccs.Length && ccs[length] != 0x00) length += ccs[length] >= 0xF1 ? 2 : 1;
        if (length > ccs.Length) throw new NvmException(NvmFault.Corrupt, "An SUC update entry has a truncated command class.");
        var list = CommandClassList.Parse(ccs[..length]);
        return new NvmSucUpdateEntry { NodeId = data[0], ChangeType = data[1], SupportedCCs = list.Supported, ControlledCCs = list.Controlled };
    }

    public static byte[] EncodeSucUpdateEntry(NvmSucUpdateEntry? entry)
    {
        var ret = new byte[SucUpdateEntrySize];
        if (entry is null) return ret;
        ret[0] = entry.NodeId;
        ret[1] = entry.ChangeType;
        var ccs = new CommandClassList(entry.SupportedCCs, entry.ControlledCCs).Encode();
        if (ccs.Length > SucUpdateNodeParmMax)
            throw new NvmException(NvmFault.InvalidModel, $"The SUC update entry for node {entry.NodeId} has too many command classes.");
        ccs.CopyTo(ret, 2);
        return ret;
    }

    public static List<NvmSucUpdateEntry> ParseSucUpdateEntries(ReadOnlySpan<byte> data, int count)
    {
        Require(data, count * SucUpdateEntrySize, "SUC update entries");
        List<NvmSucUpdateEntry> ret = [];
        for (var i = 0; i < count; i++)
            if (ParseSucUpdateEntry(data.Slice(i * SucUpdateEntrySize, SucUpdateEntrySize)) is { } entry) ret.Add(entry);
        return ret;
    }

    // ── Node information ────────────────────────────────────────────────────

    public static NvmNodeInfo ParseDeviceInfo(ReadOnlySpan<byte> data)
    {
        Require(data, DeviceInfoSize, "node information");
        var p = NodeProtocolInfo.Parse(data);
        return new NvmNodeInfo
        {
            IsListening = p.IsListening,
            FrequentListening = p.FrequentListening,
            IsRouting = p.IsRouting,
            SupportedDataRates = p.SupportedDataRates,
            ProtocolVersion = p.ProtocolVersion,
            OptionalFunctionality = p.OptionalFunctionality,
            NodeType = p.NodeType,
            SupportsSecurity = p.SupportsSecurity,
            SupportsBeaming = p.SupportsBeaming,
            GenericDeviceClass = data[3],
            SpecificDeviceClass = p.HasSpecificDeviceClass ? data[4] : null,
        };
    }

    public static byte[] EncodeDeviceInfo(NvmDeviceInfo info)
    {
        var protocol = new NodeProtocolInfo
        {
            IsListening = info.IsListening,
            FrequentListening = info.FrequentListening,
            IsRouting = info.IsRouting,
            SupportedDataRates = info.SupportedDataRates,
            ProtocolVersion = info.ProtocolVersion,
            OptionalFunctionality = info.OptionalFunctionality,
            NodeType = info.NodeType,
            SupportsSecurity = info.SupportsSecurity,
            SupportsBeaming = info.SupportsBeaming,
            HasSpecificDeviceClass = info.SpecificDeviceClass is not null,
        }.Encode();
        return [.. protocol, info.GenericDeviceClass, info.SpecificDeviceClass ?? 0];
    }

    public static NvmNodeInfo ParseNodeInfo(ReadOnlySpan<byte> data)
    {
        Require(data, NodeInfoSize, "node information");
        return ParseDeviceInfo(data) with
        {
            Neighbors = BitMask.Parse(data.Slice(DeviceInfoSize, NodeMaskSize)),
            SucUpdateIndex = data[DeviceInfoSize + NodeMaskSize],
        };
    }

    public static byte[] EncodeNodeInfo(NvmNodeInfo info) =>
        [.. EncodeDeviceInfo(info), .. BitMask.Encode(info.Neighbors, MaxNodes), info.SucUpdateIndex];

    // Byte 0: bit 0 routing, bit 1 listening, bit 2 has specific device class, bit 3 beaming, bit 4 optional
    // functionality, bits 5-6 FLiRS. Security, protocol version 3 and 100 kbit/s are always given.
    public static NvmDeviceInfo ParseLongRangeNodeInfo(ReadOnlySpan<byte> data)
    {
        Require(data, LongRangeNodeInfoSize, "Long Range node information");
        var capability = data[0];
        return new NvmDeviceInfo
        {
            IsRouting = (capability & 0x01) != 0,
            IsListening = (capability & 0x02) != 0,
            SupportsBeaming = (capability & 0x08) != 0,
            OptionalFunctionality = (capability & 0x10) != 0,
            FrequentListening = (capability & 0x60) switch
            {
                0x40 => FrequentListening.Every1000Ms,
                0x20 => FrequentListening.Every250Ms,
                _ => FrequentListening.No,
            },
            NodeType = NodeType.EndNode,
            SupportsSecurity = true,
            ProtocolVersion = 3,
            SupportedDataRates = DataRates.Rate100k,
            GenericDeviceClass = data[1],
            SpecificDeviceClass = (capability & 0x04) != 0 ? data[2] : null,
        };
    }

    public static byte[] EncodeLongRangeNodeInfo(NvmDeviceInfo info)
    {
        var capability = 0;
        if (info.IsRouting) capability |= 0x01;
        if (info.IsListening) capability |= 0x02;
        if (info.SpecificDeviceClass is not null) capability |= 0x04;
        if (info.SupportsBeaming) capability |= 0x08;
        if (info.OptionalFunctionality) capability |= 0x10;
        capability |= info.FrequentListening switch
        {
            FrequentListening.Every1000Ms => 0x40,
            FrequentListening.Every250Ms => 0x20,
            _ => 0,
        };
        return [(byte)capability, info.GenericDeviceClass, info.SpecificDeviceClass ?? 0];
    }

    // ── Checks ──────────────────────────────────────────────────────────────

    public static void Require(ReadOnlySpan<byte> data, int length, string what)
    {
        if (data.Length < length)
            throw new NvmException(NvmFault.Corrupt, $"The NVM has a truncated entry: {what} needs {length} bytes, got {data.Length}.");
    }

    public static byte ToByte(int value, string what) =>
        value is >= 0 and <= 0xFF ? (byte)value : throw new NvmException(NvmFault.InvalidModel, $"{value} is not a valid {what}.");

    // Two or more numbers with dots, e.g. "6.07" or "1.2". Returns the first two.
    public static (byte Major, byte Minor) ParseShortVersion(string version)
    {
        var parts = version.Split('.');
        if (parts.Length < 2 || !byte.TryParse(parts[0], out var major) || !byte.TryParse(parts[1], out var minor))
            throw new NvmException(NvmFault.InvalidModel, $"\"{version}\" is not a valid version.");
        return (major, minor);
    }

    // Exactly three numbers, e.g. "7.19.0".
    public static Version ParseVersion(string version) =>
        Version.TryParse(version, out var v) && v is { Build: >= 0, Revision: < 0 }
            ? v
            : throw new NvmException(NvmFault.InvalidModel, $"\"{version}\" is not a valid SDK version (expected e.g. 7.19.0).");
}
