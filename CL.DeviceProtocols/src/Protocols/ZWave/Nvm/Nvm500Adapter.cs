using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

/// <summary>Reads and changes the values in a 500-series NVM. Changes are written to the image at once.</summary>
/// <remarks>Ported from zwave-js <c>NVM500Adapter</c> (<c>nvmedit/src/lib/nvm500/adapter.ts</c>).</remarks>
internal sealed class Nvm500Adapter(Nvm500Image image) : NvmAdapter
{
    // Stands for the file format of this series in JSON; the NVM itself has none.
    private const int Format = 500;

    public override object? GetValue(NvmPropertyKind kind, int node)
    {
        switch (kind)
        {
            case NvmPropertyKind.ProtocolVersion: return image.Descriptor.ProtocolVersion;
            case NvmPropertyKind.ApplicationVersion: return image.Descriptor.FirmwareVersion;
            case NvmPropertyKind.ProtocolFileFormat:
            case NvmPropertyKind.ApplicationFileFormat: return Format;
            case NvmPropertyKind.ApplicationData: return image.Get(Nvm500Entry.HostApplicationData);
            case NvmPropertyKind.HomeId: return image.GetUInt32(Nvm500Entry.HomeId);
            case NvmPropertyKind.LearnedHomeId: return image.GetUInt32(Nvm500Entry.LearnedHomeId);
            case NvmPropertyKind.NodeId: return (ushort?)image.GetByte(Nvm500Entry.NodeId);
            case NvmPropertyKind.StaticControllerNodeId: return (ushort?)image.GetByte(Nvm500Entry.StaticControllerNodeId);
            case NvmPropertyKind.PowerModeWutTimeout: return image.GetUInt32(Nvm500Entry.PowerModeWutTimeout);
            case NvmPropertyKind.PowerLevelNormal: return ToInts(image.Get(Nvm500Entry.PowerLevelNormal));
            case NvmPropertyKind.PowerLevelLow: return ToInts(image.Get(Nvm500Entry.PowerLevelLow));
            case NvmPropertyKind.CommandClasses:
            {
                var count = image.GetByte(Nvm500Entry.CommandClassCount) ?? 0;
                return image.Get(Nvm500Entry.CommandClasses)!.Take(count).Select(b => (CommandClasses)b).ToArray();
            }
            case NvmPropertyKind.VirtualNodeIds: // only the bridge library has them
                return image.Get(Nvm500Entry.BridgeNodePool) is { } pool ? BitMask.Parse(pool) : new List<int>();
            case NvmPropertyKind.NodeIds:
                return Enumerable.Range(1, NvmEntries.MaxNodes).Where(id => NodeInfo(id) is not null).ToArray();
            case NvmPropertyKind.SucUpdateEntries:
                return NvmEntries.ParseSucUpdateEntries(image.Get(Nvm500Entry.SucNodeList), NvmEntries.SucMaxUpdates);
            case NvmPropertyKind.NodeInfo: return NodeInfo(node);
            case NvmPropertyKind.NodeRoutes:
                return new NvmRoutes(Route(Nvm500Entry.RouteCache, node), Route(Nvm500Entry.RouteCacheNlwr, node));
            default:
                if (ByteEntry(kind) is { } b) return image.GetByte(b);
                if (MaskEntry(kind) is { } m) return image.Get(m) is { } mask ? BitMask.Parse(mask) : null;
                return null; // only on the 700/800 series
        }
    }

    private static Nvm500Entry? ByteEntry(NvmPropertyKind kind) => kind switch
    {
        NvmPropertyKind.LastNodeId => Nvm500Entry.LastUsedNodeId,
        NvmPropertyKind.SucLastIndex => Nvm500Entry.SucLastIndex,
        NvmPropertyKind.ControllerConfiguration => Nvm500Entry.ControllerConfiguration,
        NvmPropertyKind.MaxNodeId => Nvm500Entry.MaxNodeId,
        NvmPropertyKind.ReservedId => Nvm500Entry.ReservedId,
        NvmPropertyKind.SystemState => Nvm500Entry.SystemState,
        NvmPropertyKind.WatchdogStarted => Nvm500Entry.WatchdogStarted,
        NvmPropertyKind.PowerMode => Nvm500Entry.PowerMode,
        NvmPropertyKind.PowerModeExtintEnable => Nvm500Entry.PowerModeExtintEnable,
        _ => null,
    };

    private static Nvm500Entry? MaskEntry(NvmPropertyKind kind) => kind switch
    {
        NvmPropertyKind.PreferredRepeaters => Nvm500Entry.PreferredRepeaters,
        NvmPropertyKind.AppRouteLock => Nvm500Entry.RouteCacheAppLock,
        NvmPropertyKind.RouteSlaveSuc => Nvm500Entry.SucRoutingSlaveList,
        NvmPropertyKind.SucPendingUpdate => Nvm500Entry.PendingUpdate,
        NvmPropertyKind.PendingDiscovery => Nvm500Entry.PendingDiscovery,
        NvmPropertyKind.VirtualNodeIds => Nvm500Entry.BridgeNodePool,
        _ => null,
    };

    private static int[]? ToInts(byte[]? data) => data is null ? null : [.. data.Select(b => (int)b)];

    private NvmNodeInfo? NodeInfo(int node)
    {
        if (image.Get(Nvm500Entry.NodeTable, node - 1) is not { } data || NvmEntries.IsFilledWith(data, 0)) return null;
        return NvmEntries.ParseDeviceInfo(data) with
        {
            Neighbors = BitMask.Parse(image.Get(Nvm500Entry.RoutingTable, node - 1)),
            SucUpdateIndex = image.Get(Nvm500Entry.SucControllerList, node - 1)![0],
        };
    }

    private NvmRoute? Route(Nvm500Entry entry, int node) =>
        image.Get(entry, node - 1) is { } data && !NvmEntries.IsFilledWith(data, 0) ? NvmEntries.ParseRoute(data) : null;

    // zwave-js cannot delete here; null only resets the values that have an empty form.
    public override bool SetValue(NvmPropertyKind kind, int node, object? value)
    {
        switch (kind)
        {
            case NvmPropertyKind.ApplicationData:
            {
                var data = (byte[]?)value;
                if (data is null)
                {
                    data = new byte[Nvm500Layout.HostApplicationDataSize];
                    data.AsSpan().Fill(0xFF);
                }
                return image.Set(Nvm500Entry.HostApplicationData, data);
            }
            case NvmPropertyKind.LearnedHomeId: return image.SetUInt32(Nvm500Entry.LearnedHomeId, (uint?)value ?? 0);
            case NvmPropertyKind.SucUpdateEntries:
                return image.Set(Nvm500Entry.SucNodeList,
                    Nvm3Files.EncodeSucUpdateEntries((IReadOnlyList<NvmSucUpdateEntry>?)value ?? [], NvmEntries.SucMaxUpdates, 0));
            case NvmPropertyKind.NodeInfo:
            {
                var info = (NvmNodeInfo?)value;
                return image.Set(Nvm500Entry.NodeTable, node - 1, info is null ? new byte[NvmEntries.DeviceInfoSize] : NvmEntries.EncodeDeviceInfo(info))
                    && image.Set(Nvm500Entry.SucControllerList, node - 1, [info?.SucUpdateIndex ?? 0xFE])
                    && image.Set(Nvm500Entry.RoutingTable, node - 1, BitMask.Encode(info?.Neighbors ?? [], NvmEntries.MaxNodes));
            }
            case NvmPropertyKind.NodeRoutes:
            {
                var routes = (NvmRoutes?)value;
                // Both first: a route that cannot be written must not leave the other one changed.
                var (lastWorking, nextToLast) = (NvmEntries.EncodeRoute(routes?.LastWorking), NvmEntries.EncodeRoute(routes?.NextToLastWorking));
                return image.Set(Nvm500Entry.RouteCache, node - 1, lastWorking)
                    && image.Set(Nvm500Entry.RouteCacheNlwr, node - 1, nextToLast);
            }
        }

        if (MaskEntry(kind) is { } mask)
        {
            if (image.Layout[mask] is not { } slot) return false;
            var data = new byte[slot.Size]; // some masks have 3 more bytes than they need
            BitMask.Encode((IReadOnlyList<int>?)value ?? [], NvmEntries.MaxNodes).CopyTo(data, 0);
            return image.Set(mask, data);
        }
        if (value is null) return false;
        if (ByteEntry(kind) is { } b) return image.Set(b, [(byte)value]);
        switch (kind)
        {
            case NvmPropertyKind.HomeId: return image.SetUInt32(Nvm500Entry.HomeId, (uint)value);
            case NvmPropertyKind.NodeId: return image.Set(Nvm500Entry.NodeId, [NvmEntries.ToByte((ushort)value, "node ID")]);
            case NvmPropertyKind.StaticControllerNodeId:
                return image.Set(Nvm500Entry.StaticControllerNodeId, [NvmEntries.ToByte((ushort)value, "SUC node ID")]);
            case NvmPropertyKind.PowerModeWutTimeout: return image.SetUInt32(Nvm500Entry.PowerModeWutTimeout, (uint)value);
            case NvmPropertyKind.PowerLevelNormal: return SetPowerLevel(Nvm500Entry.PowerLevelNormal, (IReadOnlyList<int>)value);
            case NvmPropertyKind.PowerLevelLow: return SetPowerLevel(Nvm500Entry.PowerLevelLow, (IReadOnlyList<int>)value);
            case NvmPropertyKind.CommandClasses:
            {
                var ccs = (IReadOnlyList<CommandClasses>)value;
                if (ccs.Count > Nvm500Layout.MaxCommandClasses)
                    throw new NvmException(NvmFault.InvalidModel, $"The controller can list at most {Nvm500Layout.MaxCommandClasses} command classes, not {ccs.Count}.");
                var data = new byte[Nvm500Layout.MaxCommandClasses];
                data.AsSpan().Fill(0xFF);
                for (var i = 0; i < ccs.Count; i++) data[i] = NvmEntries.ToByte((int)ccs[i], "command class");
                return image.Set(Nvm500Entry.CommandClassCount, [(byte)ccs.Count]) && image.Set(Nvm500Entry.CommandClasses, data);
            }
            default:
                // The versions and node IDs follow from other values; the rest is only on the 700/800 series.
                return false;
        }
    }

    private bool SetPowerLevel(Nvm500Entry entry, IReadOnlyList<int> levels) =>
        image.Set(entry, [.. levels.Select(l => NvmEntries.ToByte(l, "power level"))]);
}
