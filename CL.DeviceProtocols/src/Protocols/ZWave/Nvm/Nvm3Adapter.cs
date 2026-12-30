namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

/// <summary>Reads and changes the values in a 700/800-series NVM. Changes are collected per file until they are committed.</summary>
/// <remarks>Ported from zwave-js <c>NVM3Adapter</c> (<c>nvmedit/src/lib/nvm3/adapter.ts</c>).</remarks>
internal sealed class Nvm3Adapter : NvmAdapter
{
    private static readonly Version DefaultVersion = new(7, 0, 0);

    private readonly Nvm3FileSystem _fs;
    // In the order of the first change of each file; null deletes the file.
    private readonly OrderedDictionary<int, byte[]?> _pending = [];
    private Version _applicationVersion = DefaultVersion;
    private int? _protocolFormat;

    public Nvm3Adapter(Nvm3FileSystem fs)
    {
        _fs = fs;
        ReadVersions();
    }

    // The versions decide the form of other files.
    public void ReadVersions()
    {
        if (ApplicationVersion is { } a) _applicationVersion = new Version(a.Major, a.Minor, a.Patch);
        _protocolFormat = Version(Nvm3Files.ProtocolVersion)?.Format;
    }

    private int ProtocolFormat => _protocolFormat ?? throw new NvmException(NvmFault.ObjectNotFound, "The NVM has no protocol version file.");

    // ── Files ───────────────────────────────────────────────────────────────

    public byte[]? GetFile(int fileId) => _pending.TryGetValue(fileId, out var data) ? data : _fs.Get(fileId);

    public byte[] ExpectFile(int fileId) =>
        GetFile(fileId) ?? throw new NvmException(NvmFault.ObjectNotFound, $"The NVM does not have the file 0x{fileId:x}.");

    public void SetFile(int fileId, byte[]? data) => _pending[fileId] = data;

    public IEnumerable<int> FileIds =>
        _fs.FileIds.Where(id => !_pending.ContainsKey(id)).Concat(_pending.Where(p => p.Value is not null).Select(p => p.Key)).Order();

    public IReadOnlyList<KeyValuePair<int, byte[]?>> PendingFiles => [.. _pending];

    public void Commit()
    {
        _fs.SetMany(_pending);
        _pending.Clear();
        ReadVersions();
    }

    private T? Read<T>(int fileId, Func<byte[], T> parse) where T : class => GetFile(fileId) is { } data ? parse(data) : null;

    private Nvm3Version? Version(int fileId) => Read(fileId, Nvm3Version.Parse);
    private Nvm3Version? ApplicationVersion => Version(Nvm3Files.ApplicationVersion) ?? Version(Nvm3Files.ApplicationVersion800);
    private Nvm3ControllerInfo? ControllerInfo => Read(Nvm3Files.ControllerInfo, Nvm3ControllerInfo.Parse);
    private Nvm3ApplicationType? ApplicationType => Read(Nvm3Files.ApplicationType, Nvm3ApplicationType.Parse);

    // ── Get ─────────────────────────────────────────────────────────────────

    public override object? GetValue(NvmPropertyKind kind, int node) => kind switch
    {
        NvmPropertyKind.ProtocolVersion => Version(Nvm3Files.ProtocolVersion)?.Text,
        NvmPropertyKind.ProtocolFileFormat => (int?)Version(Nvm3Files.ProtocolVersion)?.Format,
        NvmPropertyKind.ApplicationVersion => ApplicationVersion?.Text,
        NvmPropertyKind.ApplicationFileFormat => (int?)ApplicationVersion?.Format,
        NvmPropertyKind.ApplicationData => GetFile(Nvm3Files.ApplicationData),
        NvmPropertyKind.ApplicationName => Read(Nvm3Files.ApplicationName, Nvm3Files.ParseName),
        NvmPropertyKind.CommandClassLists => Read(Nvm3Files.ApplicationCCs, Nvm3ApplicationCCs.Parse),
        NvmPropertyKind.RfConfig => Read(Nvm3Files.ApplicationRfConfig, d => Nvm3RfConfig.Parse(d)),
        NvmPropertyKind.IsListening => ApplicationType?.IsListening,
        NvmPropertyKind.OptionalFunctionality => ApplicationType?.OptionalFunctionality,
        NvmPropertyKind.GenericDeviceClass => ApplicationType?.GenericDeviceClass,
        NvmPropertyKind.SpecificDeviceClass => ApplicationType?.SpecificDeviceClass,
        NvmPropertyKind.HomeId => ControllerInfo?.HomeId,
        NvmPropertyKind.NodeId => ControllerInfo?.NodeId,
        NvmPropertyKind.LastNodeId => ControllerInfo?.LastNodeId,
        NvmPropertyKind.StaticControllerNodeId => ControllerInfo?.StaticControllerNodeId,
        NvmPropertyKind.SucLastIndex => ControllerInfo?.SucLastIndex,
        NvmPropertyKind.ControllerConfiguration => ControllerInfo?.ControllerConfiguration,
        NvmPropertyKind.MaxNodeId => ControllerInfo?.MaxNodeId,
        NvmPropertyKind.ReservedId => ControllerInfo?.ReservedId,
        NvmPropertyKind.SystemState => ControllerInfo?.SystemState,
        NvmPropertyKind.SucAwarenessPushNeeded => ControllerInfo?.SucAwarenessPushNeeded,
        NvmPropertyKind.LastNodeIdLongRange => ControllerInfo?.LastNodeIdLongRange,
        NvmPropertyKind.MaxNodeIdLongRange => ControllerInfo?.MaxNodeIdLongRange,
        NvmPropertyKind.ReservedIdLongRange => ControllerInfo?.ReservedIdLongRange,
        NvmPropertyKind.PrimaryLongRangeChannelId => ControllerInfo?.PrimaryLongRangeChannelId,
        NvmPropertyKind.DcdcConfig => ControllerInfo?.DcdcConfig,
        NvmPropertyKind.SucUpdateEntries => SucUpdateEntries(),
        NvmPropertyKind.LongRangeNodeIds => Read(Nvm3Files.LongRangeNodeList, Nvm3Files.ParseLongRangeNodeMask),
        NvmPropertyKind.NodeInfo => NodeInfo(node),
        NvmPropertyKind.NodeRoutes => NodeRoutes(node),
        NvmPropertyKind.LongRangeNodeInfo => LongRangeNodeInfo(node),
        _ => NodeListFile(kind) is { } fileId ? Read(fileId, Nvm3Files.ParseNodeMask) : null,
    };

    private static int? NodeListFile(NvmPropertyKind kind) => kind switch
    {
        NvmPropertyKind.PreferredRepeaters => Nvm3Files.PreferredRepeaters,
        NvmPropertyKind.NodeIds => Nvm3Files.NodeList,
        NvmPropertyKind.AppRouteLock => Nvm3Files.AppRouteLock,
        NvmPropertyKind.RouteSlaveSuc => Nvm3Files.RouteSlaveSuc,
        NvmPropertyKind.SucPendingUpdate => Nvm3Files.SucPendingUpdate,
        NvmPropertyKind.VirtualNodeIds => Nvm3Files.VirtualNodes,
        NvmPropertyKind.PendingDiscovery => Nvm3Files.PendingDiscovery,
        _ => null,
    };

    private List<NvmSucUpdateEntry>? SucUpdateEntries()
    {
        if (ProtocolFormat < 5)
            return Read(Nvm3Files.SucUpdateEntriesV0, d => NvmEntries.ParseSucUpdateEntries(d, NvmEntries.SucMaxUpdates));
        // Format 5 splits them into files, which only exist when needed.
        List<NvmSucUpdateEntry> ret = [];
        for (var i = 0; i < Nvm3Files.SucUpdateFilesV5; i++)
        {
            if (GetFile(Nvm3Files.SucUpdateEntriesFileV5(i)) is not { } data) break;
            ret.AddRange(NvmEntries.ParseSucUpdateEntries(data, Nvm3Files.SucUpdatesPerFileV5));
        }
        return ret;
    }

    private NvmNodeInfo? NodeInfo(int node)
    {
        if (ProtocolFormat < 1) return Read(Nvm3Files.NodeInfoFileV0(node), d => NvmEntries.ParseNodeInfo(d));
        var fileId = Nvm3Files.NodeInfoFileV1(node);
        return Nvm3Files.ParseNodeInfosV1(fileId, GetFile(fileId)).GetValueOrDefault(node);
    }

    // Whether a node's information file exists, even when the node is not in it.
    public bool HasNodeInfoFile(int node) =>
        GetFile(ProtocolFormat < 1 ? Nvm3Files.NodeInfoFileV0(node) : Nvm3Files.NodeInfoFileV1(node)) is not null;

    private NvmDeviceInfo? LongRangeNodeInfo(int node)
    {
        var fileId = Nvm3Files.LongRangeNodeInfoFile(node);
        return Nvm3Files.ParseLongRangeNodeInfos(fileId, GetFile(fileId)).GetValueOrDefault(node);
    }

    private NvmRoutes? NodeRoutes(int node)
    {
        // Which nodes have routes is stored separately.
        if (Read(Nvm3Files.RouteCacheExists, Nvm3Files.ParseNodeMask)?.Contains(node) != true) return null;
        if (ProtocolFormat < 1) return Read(Nvm3Files.RouteCacheFileV0(node), d => Nvm3Files.ParseRoutes(d));
        var fileId = Nvm3Files.RouteCacheFileV1(node);
        return Nvm3Files.ParseRoutesV1(fileId, GetFile(fileId)).GetValueOrDefault(node);
    }

    // ── Set and delete ──────────────────────────────────────────────────────

    public override bool SetValue(NvmPropertyKind kind, int node, object? value)
    {
        if (NodeListFile(kind) is { } listFile)
        {
            SetFile(listFile, value is null ? null : Nvm3Files.EncodeNodeMask((IReadOnlyList<int>)value));
            return true;
        }
        switch (kind)
        {
            case NvmPropertyKind.ProtocolVersion:
            case NvmPropertyKind.ProtocolFileFormat:
                SetVersion(Nvm3Files.ProtocolVersion, kind == NvmPropertyKind.ProtocolVersion, value);
                break;
            case NvmPropertyKind.ApplicationVersion:
            case NvmPropertyKind.ApplicationFileFormat:
                if (value is null)
                {
                    foreach (var id in (int[])[Nvm3Files.ApplicationVersion, Nvm3Files.ApplicationVersion800])
                        if (GetFile(id) is not null) SetFile(id, null);
                    break;
                }
                SetVersion(GetFile(Nvm3Files.ApplicationVersion) is not null ? Nvm3Files.ApplicationVersion : Nvm3Files.ApplicationVersion800,
                    kind == NvmPropertyKind.ApplicationVersion, value);
                break;
            case NvmPropertyKind.ApplicationData:
                SetFile(Nvm3Files.ApplicationData, (byte[]?)value);
                break;
            case NvmPropertyKind.ApplicationName:
                SetFile(Nvm3Files.ApplicationName, value is null ? null : Nvm3Files.EncodeName((string)value));
                break;
            case NvmPropertyKind.CommandClassLists:
                SetFile(Nvm3Files.ApplicationCCs, value is null ? null : Nvm3ApplicationCCs.Encode((NvmCommandClasses)value));
                break;
            case NvmPropertyKind.RfConfig:
                SetFile(Nvm3Files.ApplicationRfConfig, value is null ? null : Nvm3RfConfig.Encode((NvmRfConfig)value, _applicationVersion));
                break;
            case NvmPropertyKind.IsListening:
                SetApplicationType(value, (t, v) => t with { IsListening = (bool)v });
                break;
            case NvmPropertyKind.OptionalFunctionality:
                SetApplicationType(value, (t, v) => t with { OptionalFunctionality = (bool)v });
                break;
            case NvmPropertyKind.GenericDeviceClass:
                SetApplicationType(value, (t, v) => t with { GenericDeviceClass = (byte)v });
                break;
            case NvmPropertyKind.SpecificDeviceClass:
                SetApplicationType(value, (t, v) => t with { SpecificDeviceClass = (byte)v });
                break;
            case NvmPropertyKind.HomeId: SetControllerInfo(value, (c, v) => c with { HomeId = (uint)v }); break;
            case NvmPropertyKind.NodeId: SetControllerInfo(value, (c, v) => c with { NodeId = (ushort)v }); break;
            case NvmPropertyKind.LastNodeId: SetControllerInfo(value, (c, v) => c with { LastNodeId = (byte)v }); break;
            case NvmPropertyKind.StaticControllerNodeId: SetControllerInfo(value, (c, v) => c with { StaticControllerNodeId = (ushort)v }); break;
            case NvmPropertyKind.SucLastIndex: SetControllerInfo(value, (c, v) => c with { SucLastIndex = (byte)v }); break;
            case NvmPropertyKind.ControllerConfiguration: SetControllerInfo(value, (c, v) => c with { ControllerConfiguration = (byte)v }); break;
            case NvmPropertyKind.MaxNodeId: SetControllerInfo(value, (c, v) => c with { MaxNodeId = (byte)v }); break;
            case NvmPropertyKind.ReservedId: SetControllerInfo(value, (c, v) => c with { ReservedId = (byte)v }); break;
            case NvmPropertyKind.SystemState: SetControllerInfo(value, (c, v) => c with { SystemState = (byte)v }); break;
            case NvmPropertyKind.SucAwarenessPushNeeded: SetControllerInfo(value, (c, v) => c with { SucAwarenessPushNeeded = (byte)v }); break;
            case NvmPropertyKind.LastNodeIdLongRange: SetControllerInfo(value, (c, v) => c with { LastNodeIdLongRange = (ushort)v }); break;
            case NvmPropertyKind.MaxNodeIdLongRange: SetControllerInfo(value, (c, v) => c with { MaxNodeIdLongRange = (ushort)v }); break;
            case NvmPropertyKind.ReservedIdLongRange: SetControllerInfo(value, (c, v) => c with { ReservedIdLongRange = (ushort)v }); break;
            case NvmPropertyKind.PrimaryLongRangeChannelId: SetControllerInfo(value, (c, v) => c with { PrimaryLongRangeChannelId = (byte)v }); break;
            case NvmPropertyKind.DcdcConfig: SetControllerInfo(value, (c, v) => c with { DcdcConfig = (byte)v }); break;
            case NvmPropertyKind.LongRangeNodeIds:
                SetFile(Nvm3Files.LongRangeNodeList, value is null ? null : Nvm3Files.EncodeLongRangeNodeMask((IReadOnlyList<int>)value));
                break;
            case NvmPropertyKind.SucUpdateEntries:
                SetSucUpdateEntries((IReadOnlyList<NvmSucUpdateEntry>?)value);
                break;
            case NvmPropertyKind.NodeInfo:
                SetNodeInfo(node, (NvmNodeInfo?)value);
                break;
            case NvmPropertyKind.NodeRoutes:
                SetNodeRoutes(node, (NvmRoutes?)value);
                break;
            case NvmPropertyKind.LongRangeNodeInfo:
            {
                var fileId = Nvm3Files.LongRangeNodeInfoFile(node);
                SetInFile(fileId, Nvm3Files.ParseLongRangeNodeInfos(fileId, GetFile(fileId)), node, (NvmDeviceInfo?)value, Nvm3Files.EncodeLongRangeNodeInfos);
                break;
            }
            default:
                return false; // only on the 500 series
        }
        return true;
    }

    private void SetVersion(int fileId, bool isVersion, object? value)
    {
        if (value is null)
        {
            SetFile(fileId, null);
            return;
        }
        var file = Nvm3Version.Parse(ExpectFile(fileId));
        SetFile(fileId, (isVersion
            ? Nvm3Version.From(file.Format, NvmEntries.ParseVersion((string)value))
            : file with { Format = NvmEntries.ToByte((int)value, "file format") }).Encode());
    }

    // Values that share a file: setting one needs the file, deleting one deletes them all.
    private void SetControllerInfo(object? value, Func<Nvm3ControllerInfo, object, Nvm3ControllerInfo> change) =>
        SetFile(Nvm3Files.ControllerInfo, value is null ? null : change(Nvm3ControllerInfo.Parse(ExpectFile(Nvm3Files.ControllerInfo)), value).Encode());

    private void SetApplicationType(object? value, Func<Nvm3ApplicationType, object, Nvm3ApplicationType> change) =>
        SetFile(Nvm3Files.ApplicationType, value is null ? null : change(Nvm3ApplicationType.Parse(ExpectFile(Nvm3Files.ApplicationType)), value).Encode());

    private void SetSucUpdateEntries(IReadOnlyList<NvmSucUpdateEntry>? entries)
    {
        if (ProtocolFormat < 5)
        {
            SetFile(Nvm3Files.SucUpdateEntriesV0, entries is null ? null : Nvm3Files.EncodeSucUpdateEntries(entries, NvmEntries.SucMaxUpdates, 0));
            return;
        }
        for (var i = 0; i < Nvm3Files.SucUpdateFilesV5; i++)
        {
            var fileId = Nvm3Files.SucUpdateEntriesFileV5(i);
            NvmSucUpdateEntry[] part = [.. (entries ?? []).Skip(i * Nvm3Files.SucUpdatesPerFileV5).Take(Nvm3Files.SucUpdatesPerFileV5)];
            if (part.Length > 0) SetFile(fileId, Nvm3Files.EncodeSucUpdateEntries(part, Nvm3Files.SucUpdatesPerFileV5, 0xFF));
            else if (GetFile(fileId) is not null) SetFile(fileId, null);
        }
    }

    private void SetNodeInfo(int node, NvmNodeInfo? info)
    {
        if (ProtocolFormat < 1)
        {
            SetFile(Nvm3Files.NodeInfoFileV0(node), info is null ? null : NvmEntries.EncodeNodeInfo(info));
            return;
        }
        var fileId = Nvm3Files.NodeInfoFileV1(node);
        SetInFile(fileId, Nvm3Files.ParseNodeInfosV1(fileId, GetFile(fileId)), node, info, Nvm3Files.EncodeNodeInfosV1);
    }

    private void SetNodeRoutes(int node, NvmRoutes? routes)
    {
        if (ProtocolFormat < 1)
        {
            var fileId = Nvm3Files.RouteCacheFileV0(node);
            if (routes is not null) SetFile(fileId, Nvm3Files.EncodeRoutes(routes));
            else if (GetFile(fileId) is not null) SetFile(fileId, null);
        }
        else
        {
            var fileId = Nvm3Files.RouteCacheFileV1(node);
            SetInFile(fileId, Nvm3Files.ParseRoutesV1(fileId, GetFile(fileId)), node, routes, Nvm3Files.EncodeRoutesV1);
        }

        var exists = Read(Nvm3Files.RouteCacheExists, Nvm3Files.ParseNodeMask) ?? [];
        if (routes is null ? !exists.Remove(node) : exists.Contains(node)) return;
        if (routes is not null) exists.Add(node);
        SetFile(Nvm3Files.RouteCacheExists, Nvm3Files.EncodeNodeMask(exists));
    }

    // Changes one node in a file for several nodes; a file without nodes is deleted.
    private void SetInFile<T>(int fileId, SortedDictionary<int, T> items, int node, T? item, Func<int, SortedDictionary<int, T>, byte[]> encode) where T : class
    {
        if (item is not null) items[node] = item;
        else if (!items.Remove(node)) return;
        SetFile(fileId, items.Count == 0 ? null : encode(fileId, items));
    }
}
