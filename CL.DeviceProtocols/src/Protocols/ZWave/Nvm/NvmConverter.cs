using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

/// <summary>What <see cref="NvmConverter.Migrate"/> takes over from the source. By default everything.</summary>
/// <remarks>Ported from zwave-js <c>MigrateNVMOptions</c>.</remarks>
public sealed record NvmMigrateOptions
{
    /// <summary>Keep the data the host application stored.</summary>
    public bool PreserveApplicationData { get; init; } = true;
    /// <summary>Keep the network changes the SUC remembers for other controllers.</summary>
    public bool PreserveSucUpdateEntries { get; init; } = true;
    /// <summary>Keep the last working routes and the priority route flags.</summary>
    public bool PreserveRoutes { get; init; } = true;
    /// <summary>Keep the neighbor lists.</summary>
    public bool PreserveNeighbors { get; init; } = true;

    internal bool PreserveAll => PreserveApplicationData && PreserveSucUpdateEntries && PreserveRoutes && PreserveNeighbors;
}

/// <summary>
/// Reads and writes the NVM images of 500, 700 and 800-series controllers, and converts an image from one controller so
/// that it fits another. Nothing here talks to a controller.
/// </summary>
/// <remarks>
/// Ported from zwave-js <c>nvmedit/src/convert.ts</c>, whose output it matches byte for byte except where the zwave-js
/// result is wrong: a controller information file for SDK 7.15.3 or newer always has the Long Range form (zwave-js writes
/// the old form for sources older than that, which the controller ignores, so it loses its home ID), unused slots in the
/// Long Range node files stay empty, and power levels above 12.7 dBm are limited to that for SDK versions before 7.18.1
/// (zwave-js lets them wrap around to negative ones).
/// </remarks>
public static class NvmConverter
{
    // The application version files we can write. Newer firmware updates them itself.
    private static readonly Version HighestApplicationVersion = new(7, 21, 0);
    private static readonly Version Sdk7153 = new(7, 15, 3);
    private static readonly Version Sdk716 = new(7, 16, 0);
    private static readonly Version Sdk721 = new(7, 21, 0);
    private static readonly Version BrokenVersion = new(255, 0, 0);

    // The version of the protocol version file only changes with the file format.
    private static readonly (Version Version, int Format)[] ProtocolFormats =
    [
        (new(7, 19, 0), 5), (new(7, 17, 0), 4), (Sdk7153, 3), (new(7, 12, 0), 2), (new(7, 11, 0), 1), (new(7, 0, 0), 0),
    ];

    private const byte FlagOnOtherNetwork = 0x02;
    private const byte FlagSisPresent = 0x04;
    private const byte FlagWasRealPrimary = 0x08;
    private const byte FlagSuc = 0x10;
    private const byte StaticController = 0x02;
    private const byte PcController = 0x01;
    private const int MaxApplicationData700 = 512;

    // ── Public API ──────────────────────────────────────────────────────────

    /// <summary>
    /// Reads a 700/800-series NVM. Fails with <see cref="ZWaveErrors.NvmInvalid"/> when it is something else or damaged,
    /// <see cref="ZWaveErrors.NvmNotSupported"/> when its format is newer than known, and
    /// <see cref="ZWaveErrors.NvmObjectNotFound"/> when a needed file is missing.
    /// </summary>
    /// <param name="nvm">The raw NVM, as from <c>ZWaveDriver.BackupNvmRawAsync</c>.</param>
    public static Result<NvmModel> Read700(ReadOnlyMemory<byte> nvm) => NvmException.Guard(() => Parse700(nvm.ToArray()));

    /// <summary>
    /// Reads a 500-series NVM (SDK 6.61 and newer). Fails with <see cref="ZWaveErrors.NvmNotSupported"/> when no known layout fits.
    /// </summary>
    /// <param name="nvm">The raw NVM.</param>
    public static Result<Nvm500Model> Read500(ReadOnlyMemory<byte> nvm) => NvmException.Guard(() => Parse500(nvm.ToArray()));

    /// <summary>
    /// Writes a 700/800-series NVM: 48 KiB, or 40 KiB when <see cref="Nvm3Meta.SharedFileSystem"/> is set. The file formats
    /// follow the SDK version; for versions newer than known the newest known formats are written, which the firmware
    /// updates when it starts.
    /// </summary>
    /// <param name="model">The content.</param>
    /// <param name="sdkVersion">The SDK version of the controller that gets the NVM, e.g. <c>7.19.0</c>.</param>
    public static Result<byte[]> Write700(NvmModel model, string sdkVersion)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sdkVersion);
        return NvmException.Guard(() => Build700(model, sdkVersion));
    }

    /// <summary>
    /// Writes a 500-series NVM. It only has the part that is in use, which is less than the size of the NVM; the first two
    /// bytes point to its last byte.
    /// </summary>
    /// <param name="model">The content; needs <see cref="Nvm500Model.Meta"/>.</param>
    /// <param name="protocolVersion">The protocol version of the controller that gets the NVM, e.g. <c>6.07</c>.</param>
    public static Result<byte[]> Write500(Nvm500Model model, string protocolVersion)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(protocolVersion);
        return NvmException.Guard(() => Build500(model, protocolVersion));
    }

    /// <summary>
    /// Converts the content of a 500-series NVM for the 700/800 series. The power settings are left out, because the series
    /// do not share them.
    /// </summary>
    /// <param name="model">The content.</param>
    /// <param name="truncateApplicationData">
    /// The 700 series has room for 512 bytes of application data. When there is more, it is cut off if this is true, else
    /// the conversion fails with <see cref="ZWaveErrors.NvmModelInvalid"/>.
    /// </param>
    public static Result<NvmModel> Convert500To700(Nvm500Model model, bool truncateApplicationData = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        return NvmException.Guard(() => To700(model, truncateApplicationData));
    }

    /// <summary>
    /// Converts the content of a 700/800-series NVM for the 500 series. Long Range nodes are lost. The power settings get
    /// their defaults, and <see cref="Nvm500Model.Meta"/> must be set before the result can be written.
    /// </summary>
    /// <param name="model">The content.</param>
    public static Result<Nvm500Model> Convert700To500(NvmModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return NvmException.Guard(() => To500(model));
    }

    /// <summary>
    /// Converts an NVM so that it can be written to another controller. The network (home ID, nodes, routes, ...) comes from
    /// the source; the format, the firmware version and between series also the power settings come from the target.
    /// <para>
    /// The source is returned unchanged when the target's firmware can read it as it is. That is also the case when both have
    /// an unknown format: <b>then nothing checked that they fit together.</b>
    /// </para>
    /// </summary>
    /// <param name="source">The NVM to convert.</param>
    /// <param name="target">The present NVM of the controller that gets the result.</param>
    /// <param name="options">What to take over from the source.</param>
    /// <returns>The NVM to write. For a 500-series target it only has the part that is in use.</returns>
    public static Result<byte[]> Migrate(ReadOnlyMemory<byte> source, ReadOnlyMemory<byte> target, NvmMigrateOptions? options = null) =>
        NvmException.Guard(() => MigrateCore(source.ToArray(), target.ToArray(), options ?? new NvmMigrateOptions()));

    // ── 700/800 series: read ────────────────────────────────────────────────

    private static NvmModel Parse700(byte[] nvm)
    {
        var fs = Nvm3FileSystem.Open(new NvmMemory(nvm));
        var adapter = new Nvm3Adapter(fs);

        if (!fs.Has(Nvm3Files.ProtocolVersion)
            // SDK 7.23.0 and 7.23.1 do not write the protocol version file. These files show that it is one of them.
            && fs.Get(Nvm3Files.ApplicationRfConfig)?.Length == 9
            && fs.Has(Nvm3Files.ApplicationVersion800)
            && fs.Has(Nvm3Files.LongRangeNodeList)
            && fs.Get(Nvm3Files.ControllerInfo)?.Length == 22)
        {
            adapter.SetFile(Nvm3Files.ProtocolVersion, new Nvm3Version(5, 7, 23, 0).Encode()); // never written
            adapter.ReadVersions();
        }

        var format = adapter.Get(NvmProperties.ProtocolFileFormat);
        if (format > Nvm3Files.MaxProtocolFileFormat)
            throw new NvmException(NvmFault.NotSupported, $"Unsupported protocol file format {format}.", format);

        var flags = NodeFlags.Read(adapter);
        SortedDictionary<int, NvmNode> nodes = [];
        foreach (var id in adapter.Get(NvmProperties.NodeIds))
        {
            if (id > NvmEntries.MaxNodes) continue; // the list has no room for more
            if (!adapter.HasNodeInfoFile(id)) throw new NvmException(NvmFault.ObjectNotFound, $"The NVM has no information about node {id}.");
            // A listed node whose slot in the file is empty gets empty information.
            nodes[id] = flags.ToNode(id, (NvmNodeInfo?)adapter.Find(NvmProperties.NodeInfo(id)) ?? new NvmNodeInfo(),
                (NvmRoutes?)adapter.Find(NvmProperties.NodeRoutes(id)));
        }
        // Virtual nodes without information are only in the list of virtual nodes.
        foreach (var id in flags.Virtual) nodes.TryAdd(id, new NvmNode { IsVirtual = true });

        SortedDictionary<int, NvmDeviceInfo> longRangeNodes = [];
        foreach (var id in (IReadOnlyList<int>?)adapter.Find(NvmProperties.LongRangeNodeIds) ?? [])
        {
            adapter.ExpectFile(Nvm3Files.LongRangeNodeInfoFile(id));
            longRangeNodes[id] = (NvmDeviceInfo?)adapter.Find(NvmProperties.LongRangeNodeInfo(id))
                ?? new NvmDeviceInfo { ProtocolVersion = 3, SupportsSecurity = true };
        }

        var info = Nvm3ControllerInfo.Parse(adapter.ExpectFile(Nvm3Files.ControllerInfo));
        var type = Nvm3ApplicationType.Parse(adapter.ExpectFile(Nvm3Files.ApplicationType));
        var applicationFormat = adapter.Get(NvmProperties.ApplicationFileFormat);
        return new NvmModel
        {
            Format = format,
            ApplicationFileFormat = applicationFormat == 0 ? null : applicationFormat,
            Meta = fs.Meta,
            Nodes = nodes,
            LongRangeNodes = longRangeNodes.Count == 0 ? null : longRangeNodes,
            Controller = new NvmController
            {
                ProtocolVersion = adapter.Get(NvmProperties.ProtocolVersion),
                ApplicationVersion = adapter.Get(NvmProperties.ApplicationVersion),
                HomeId = info.HomeId,
                NodeId = info.NodeId,
                LastNodeId = info.LastNodeId,
                StaticControllerNodeId = info.StaticControllerNodeId,
                SucLastIndex = info.SucLastIndex,
                ControllerConfiguration = info.ControllerConfiguration,
                SucUpdateEntries = adapter.Get(NvmProperties.SucUpdateEntries),
                SucAwarenessPushNeeded = info.SucAwarenessPushNeeded,
                MaxNodeId = info.MaxNodeId,
                ReservedId = info.ReservedId,
                SystemState = info.SystemState,
                LastNodeIdLongRange = info.LastNodeIdLongRange,
                MaxNodeIdLongRange = info.MaxNodeIdLongRange,
                ReservedIdLongRange = info.ReservedIdLongRange,
                PrimaryLongRangeChannelId = info.PrimaryLongRangeChannelId,
                DcdcConfig = info.DcdcConfig,
                RfConfig = (NvmRfConfig?)adapter.Find(NvmProperties.RfConfig),
                PreferredRepeaters = (IReadOnlyList<int>?)adapter.Find(NvmProperties.PreferredRepeaters),
                IsListening = type.IsListening,
                OptionalFunctionality = type.OptionalFunctionality,
                GenericDeviceClass = type.GenericDeviceClass,
                SpecificDeviceClass = type.SpecificDeviceClass,
                CommandClasses = adapter.Get(NvmProperties.CommandClassLists),
                ApplicationData = (byte[]?)adapter.Find(NvmProperties.ApplicationData),
                ApplicationName = (string?)adapter.Find(NvmProperties.ApplicationName),
            },
        };
    }

    // The per-node flags, which both series store as node masks.
    private sealed record NodeFlags(HashSet<int> AppRouteLock, HashSet<int> RouteSlaveSuc, HashSet<int> SucPendingUpdate,
        SortedSet<int> Virtual, HashSet<int> PendingDiscovery)
    {
        public static NodeFlags Read(NvmAdapter adapter) => new(
            [.. adapter.Get(NvmProperties.AppRouteLock)],
            [.. adapter.Get(NvmProperties.RouteSlaveSuc)],
            [.. adapter.Get(NvmProperties.SucPendingUpdate)],
            [.. adapter.Get(NvmProperties.VirtualNodeIds)],
            [.. adapter.Get(NvmProperties.PendingDiscovery)]);

        public NvmNode ToNode(int id, NvmNodeInfo info, NvmRoutes? routes) => new()
        {
            IsVirtual = Virtual.Contains(id),
            Info = info,
            AppRouteLock = AppRouteLock.Contains(id),
            RouteSlaveSuc = RouteSlaveSuc.Contains(id),
            SucPendingUpdate = SucPendingUpdate.Contains(id),
            PendingDiscovery = PendingDiscovery.Contains(id),
            LastWorkingRoute = routes?.LastWorking,
            NextToLastWorkingRoute = routes?.NextToLastWorking,
        };

        public static void Write(NvmAdapter adapter, IEnumerable<KeyValuePair<int, NvmNode>> nodes)
        {
            var list = nodes.ToList();
            adapter.Set(NvmProperties.AppRouteLock, Ids(n => n.Info is not null && n.AppRouteLock));
            adapter.Set(NvmProperties.RouteSlaveSuc, Ids(n => n.Info is not null && n.RouteSlaveSuc));
            adapter.Set(NvmProperties.SucPendingUpdate, Ids(n => n.Info is not null && n.SucPendingUpdate));
            adapter.Set(NvmProperties.VirtualNodeIds, Ids(n => n.Info is null || n.IsVirtual));
            adapter.Set(NvmProperties.PendingDiscovery, Ids(n => n.Info is not null && n.PendingDiscovery));

            int[] Ids(Func<NvmNode, bool> predicate) => [.. list.Where(n => predicate(n.Value)).Select(n => n.Key)];
        }
    }

    // ── 700/800 series: write ───────────────────────────────────────────────

    private static byte[] Build700(NvmModel model, string sdkVersion)
    {
        var sdk = NvmEntries.ParseVersion(sdkVersion);
        var nodes = CheckNodeIds(model.Nodes, 1, NvmEntries.MaxNodes);
        var longRangeNodes = CheckNodeIds(model.LongRangeNodes, Nvm3Files.FirstLongRangeNodeId, NvmProperties.MaxLongRangeNodeId);
        var c = model.Controller;

        var shared = model.Meta?.SharedFileSystem == true;
        var ret = new byte[shared ? Nvm3FileSystem.SharedSize : Nvm3FileSystem.ApplicationSize + Nvm3FileSystem.ProtocolSize];
        var fs = Nvm3FileSystem.Erase(new NvmMemory(ret), model.Meta);

        var applicationVersion = sdk <= HighestApplicationVersion ? sdk : HighestApplicationVersion;
        // Everything below 7.11 uses the first format.
        var (protocolVersion, format) = ProtocolFormats.FirstOrDefault(f => sdk >= f.Version, ProtocolFormats[^1]);

        fs.Set(shared ? Nvm3Files.ApplicationVersion800 : Nvm3Files.ApplicationVersion, Nvm3Version.From(0, applicationVersion).Encode());
        // zwave-js writes this file twice; keep the output the same.
        fs.Set(Nvm3Files.ProtocolVersion, Nvm3Version.From(format, protocolVersion).Encode());
        fs.Set(Nvm3Files.ProtocolVersion, Nvm3Version.From(format, protocolVersion).Encode());

        var adapter = new Nvm3Adapter(fs);

        // Application data
        adapter.SetFile(Nvm3Files.ApplicationType,
            new Nvm3ApplicationType(c.IsListening, c.OptionalFunctionality, c.GenericDeviceClass, c.SpecificDeviceClass).Encode());
        adapter.Set(NvmProperties.CommandClassLists, c.CommandClasses);

        // The form of this file must fit the application version, or the controller ignores it and all changes to it.
        var rf = c.RfConfig ?? new NvmRfConfig { Region = (RFRegion)0xFF, TxPower = 0, Measured0dBm = 3.3 };
        if (sdk >= Sdk7153) rf = rf with { EnablePti = rf.EnablePti ?? 0, MaxTxPower = rf.MaxTxPower ?? 14.0 };
        if (sdk >= Sdk721) rf = rf with { NodeIdType = rf.NodeIdType ?? NodeIdType.Short };
        adapter.SetFile(Nvm3Files.ApplicationRfConfig, Nvm3RfConfig.Encode(rf, sdk));

        if (c.ApplicationData is { Length: > 0 } data) adapter.Set(NvmProperties.ApplicationData, data);
        // Only the 800 series seems to use the name.
        if (!string.IsNullOrEmpty(c.ApplicationName) && shared) adapter.Set(NvmProperties.ApplicationName, c.ApplicationName);

        // Protocol data. The list of nodes with routes must exist, also when there are none.
        adapter.SetFile(Nvm3Files.RouteCacheExists, Nvm3Files.EncodeNodeMask([]));
        foreach (var (id, node) in nodes)
        {
            if (node.Info is null) continue;
            adapter.Set(NvmProperties.NodeInfo(id), node.Info);
            if (node.LastWorkingRoute is not null || node.NextToLastWorkingRoute is not null)
                adapter.Set(NvmProperties.NodeRoutes(id),
                    new NvmRoutes(node.LastWorkingRoute ?? NvmEntries.EmptyRoute, node.NextToLastWorkingRoute ?? NvmEntries.EmptyRoute));
        }
        adapter.Set(NvmProperties.NodeIds, [.. nodes.Where(n => n.Value.Info is not null).Select(n => n.Key)]);

        foreach (var (id, node) in longRangeNodes) adapter.Set(NvmProperties.LongRangeNodeInfo(id), node);
        adapter.Set(NvmProperties.LongRangeNodeIds, [.. longRangeNodes.Select(n => n.Key)]);

        var info = new Nvm3ControllerInfo
        {
            HomeId = c.HomeId,
            NodeId = c.NodeId,
            LastNodeId = c.LastNodeId,
            StaticControllerNodeId = c.StaticControllerNodeId,
            SucLastIndex = c.SucLastIndex,
            ControllerConfiguration = c.ControllerConfiguration,
            MaxNodeId = c.MaxNodeId,
            ReservedId = c.ReservedId,
            SystemState = c.SystemState,
        };
        if (format >= 3)
        {
            // Without the Long Range values the controller ignores the file and has no home ID.
            info = info with
            {
                LastNodeIdLongRange = c.LastNodeIdLongRange ?? 255,
                MaxNodeIdLongRange = c.MaxNodeIdLongRange ?? 0,
                ReservedIdLongRange = c.ReservedIdLongRange ?? 0,
                PrimaryLongRangeChannelId = c.PrimaryLongRangeChannelId ?? 0,
                DcdcConfig = c.DcdcConfig ?? 255,
            };
        }
        else if (c.SucAwarenessPushNeeded is { } aware)
        {
            info = info with { SucAwarenessPushNeeded = aware };
        }
        else
        {
            info = info with
            {
                LastNodeIdLongRange = c.LastNodeIdLongRange,
                MaxNodeIdLongRange = c.MaxNodeIdLongRange,
                ReservedIdLongRange = c.ReservedIdLongRange,
                PrimaryLongRangeChannelId = c.PrimaryLongRangeChannelId,
                DcdcConfig = c.DcdcConfig,
            };
        }
        adapter.SetFile(Nvm3Files.ControllerInfo, info.Encode());

        NodeFlags.Write(adapter, nodes);
        if (c.PreferredRepeaters is { Count: > 0 } repeaters) adapter.Set(NvmProperties.PreferredRepeaters, repeaters);
        adapter.Set(NvmProperties.SucUpdateEntries, c.SucUpdateEntries);
        adapter.Commit();
        return ret;
    }

    // Returns the nodes in the order of their IDs.
    private static List<KeyValuePair<int, T>> CheckNodeIds<T>(IReadOnlyDictionary<int, T>? nodes, int min, int max)
    {
        List<KeyValuePair<int, T>> ret = [.. (nodes ?? new Dictionary<int, T>()).OrderBy(n => n.Key)];
        foreach (var (id, _) in ret)
            if (id < min || id > max) throw new NvmException(NvmFault.InvalidModel, $"{id} is not a valid node ID ({min} to {max}).");
        return ret;
    }

    // ── 500 series ──────────────────────────────────────────────────────────

    private static Nvm500Model Parse500(byte[] nvm)
    {
        var image = Nvm500Image.Open(new NvmMemory(nvm));
        var adapter = new Nvm500Adapter(image);
        var flags = NodeFlags.Read(adapter);

        SortedDictionary<int, NvmNode> nodes = [];
        for (var id = 1; id <= NvmEntries.MaxNodes; id++)
        {
            if (adapter.Find(NvmProperties.NodeInfo(id)) is NvmNodeInfo info)
                nodes[id] = flags.ToNode(id, info, adapter.Get(NvmProperties.NodeRoutes(id)));
            else if (flags.Virtual.Contains(id))
                nodes[id] = new NvmNode { IsVirtual = true };
        }

        var descriptor = image.Descriptor;
        var learnedHomeId = adapter.Get(NvmProperties.LearnedHomeId);
        return new Nvm500Model
        {
            Meta = new Nvm500Meta
            {
                Library = image.Layout.Library,
                ManufacturerId = descriptor.ManufacturerId,
                FirmwareId = descriptor.FirmwareId,
                ProductType = descriptor.ProductType,
                ProductId = descriptor.ProductId,
            },
            Nodes = nodes,
            Controller = new Nvm500Controller
            {
                ProtocolVersion = descriptor.ProtocolVersion,
                ApplicationVersion = descriptor.FirmwareVersion,
                OwnHomeId = adapter.Get(NvmProperties.HomeId),
                LearnedHomeId = learnedHomeId == 0 ? null : learnedHomeId,
                NodeId = (byte)adapter.Get(NvmProperties.NodeId),
                LastNodeId = adapter.Get(NvmProperties.LastNodeId),
                StaticControllerNodeId = (byte)adapter.Get(NvmProperties.StaticControllerNodeId),
                SucLastIndex = adapter.Get(NvmProperties.SucLastIndex),
                ControllerConfiguration = adapter.Get(NvmProperties.ControllerConfiguration),
                SucUpdateEntries = adapter.Get(NvmProperties.SucUpdateEntries),
                MaxNodeId = adapter.Get(NvmProperties.MaxNodeId),
                ReservedId = adapter.Get(NvmProperties.ReservedId),
                SystemState = (byte?)adapter.Find(NvmProperties.SystemState),
                WatchdogStarted = adapter.Get(NvmProperties.WatchdogStarted),
                RfConfig = new Nvm500RfConfig
                {
                    PowerLevelNormal = (IReadOnlyList<int>?)adapter.Find(NvmProperties.PowerLevelNormal),
                    PowerLevelLow = (IReadOnlyList<int>?)adapter.Find(NvmProperties.PowerLevelLow),
                    PowerMode = (byte?)adapter.Find(NvmProperties.PowerMode),
                    PowerModeExtintEnable = (byte?)adapter.Find(NvmProperties.PowerModeExtintEnable),
                    PowerModeWutTimeout = (uint?)adapter.Find(NvmProperties.PowerModeWutTimeout),
                },
                PreferredRepeaters = adapter.Get(NvmProperties.PreferredRepeaters),
                CommandClasses = adapter.Get(NvmProperties.CommandClasses),
                ApplicationData = adapter.Get(NvmProperties.ApplicationData),
            },
        };
    }

    private static byte[] Build500(Nvm500Model model, string protocolVersion)
    {
        var meta = model.Meta ?? throw new NvmException(NvmFault.InvalidModel, "The product and library (Meta) are needed to write a 500-series NVM.");
        var nodes = CheckNodeIds(model.Nodes, 1, NvmEntries.MaxNodes);
        var c = model.Controller;
        var layout = Nvm500Layout.All.FirstOrDefault(l => l.Library == meta.Library && l.ProtocolVersions.Contains(protocolVersion))
            ?? throw new NvmException(NvmFault.NotSupported,
                $"No 500-series NVM layout is known for protocol version {protocolVersion} and the {meta.Library.ToString().ToLowerInvariant()} library. "
                + "To convert 500-series NVMs, both controllers must use Z-Wave SDK 6.61 or newer.");

        var ret = new byte[layout.Size];
        var adapter = new Nvm500Adapter(Nvm500Image.Erase(new NvmMemory(ret), layout,
            new Nvm500Descriptor(meta.ManufacturerId, meta.FirmwareId, meta.ProductType, meta.ProductId, c.ApplicationVersion, protocolVersion)));

        // Values the layout does not have are left out.
        adapter.Set(NvmProperties.HomeId, c.OwnHomeId);
        adapter.Set(NvmProperties.LearnedHomeId, c.LearnedHomeId ?? 0);
        adapter.Set(NvmProperties.NodeId, c.NodeId);
        adapter.Set(NvmProperties.LastNodeId, c.LastNodeId);
        adapter.Set(NvmProperties.MaxNodeId, c.MaxNodeId);
        adapter.Set(NvmProperties.ReservedId, c.ReservedId);
        adapter.Set(NvmProperties.StaticControllerNodeId, c.StaticControllerNodeId);
        adapter.Set(NvmProperties.ControllerConfiguration, c.ControllerConfiguration);
        adapter.Set(NvmProperties.SucUpdateEntries, c.SucUpdateEntries);
        adapter.Set(NvmProperties.SucLastIndex, c.SucLastIndex);
        if (c.SystemState is { } state) adapter.Set(NvmProperties.SystemState, state);
        adapter.Set(NvmProperties.WatchdogStarted, c.WatchdogStarted);
        if (c.RfConfig.PowerLevelNormal is { } normal) adapter.Set(NvmProperties.PowerLevelNormal, normal);
        if (c.RfConfig.PowerLevelLow is { } low) adapter.Set(NvmProperties.PowerLevelLow, low);
        if (c.RfConfig.PowerMode is { } mode) adapter.Set(NvmProperties.PowerMode, mode);
        if (c.RfConfig.PowerModeExtintEnable is { } extint) adapter.Set(NvmProperties.PowerModeExtintEnable, extint);
        if (c.RfConfig.PowerModeWutTimeout is { } timeout) adapter.Set(NvmProperties.PowerModeWutTimeout, timeout);
        adapter.Set(NvmProperties.PreferredRepeaters, c.PreferredRepeaters);
        adapter.Set(NvmProperties.CommandClasses, c.CommandClasses);
        if (c.ApplicationData is { Length: > 0 } data) adapter.Set(NvmProperties.ApplicationData, data);

        foreach (var (id, node) in nodes)
        {
            if (node.Info is null) continue;
            adapter.Set(NvmProperties.NodeInfo(id), node.Info);
            if (node.LastWorkingRoute is not null || node.NextToLastWorkingRoute is not null)
                adapter.Set(NvmProperties.NodeRoutes(id), new NvmRoutes(node.LastWorkingRoute, node.NextToLastWorkingRoute));
        }
        NodeFlags.Write(adapter, nodes);
        return ret;
    }

    // ── Between the series ──────────────────────────────────────────────────

    private static NvmModel To700(Nvm500Model model, bool truncateApplicationData)
    {
        var c = model.Controller;
        // The 500 series only has the controller's device class and flags in its own node entry.
        var own = model.Nodes.GetValueOrDefault(c.NodeId == 0 ? 1 : c.NodeId)?.Info
            ?? new NvmNodeInfo { IsListening = true, GenericDeviceClass = StaticController, SpecificDeviceClass = PcController };

        // On some controllers this is 0xFF, i.e. not set (zwave-js issue 6055). Then assume the primary with SUC and SIS.
        var configuration = c.ControllerConfiguration == 0xFF ? (byte)(FlagSisPresent | FlagWasRealPrimary | FlagSuc) : c.ControllerConfiguration;
        uint homeId;
        ushort nodeId;
        if ((configuration & FlagOnOtherNetwork) != 0 && c.LearnedHomeId is { } learned && c.NodeId != 0)
        {
            // The controller joined the network.
            homeId = learned;
            nodeId = c.NodeId;
        }
        else
        {
            // The controller started the network itself. Then its node ID is not stored; 1 is a good default.
            homeId = c.OwnHomeId;
            configuration &= unchecked((byte)~FlagOnOtherNetwork);
            nodeId = (configuration & FlagSuc) != 0 && c.StaticControllerNodeId != 0 ? c.StaticControllerNodeId : (byte)1;
        }

        return new NvmModel
        {
            // Writing it for a 700-series SDK version sets the actual format and protocol version.
            Format = 0,
            Nodes = model.Nodes,
            Controller = new NvmController
            {
                ProtocolVersion = c.ProtocolVersion,
                ApplicationVersion = c.ApplicationVersion,
                HomeId = homeId,
                NodeId = nodeId,
                LastNodeId = c.LastNodeId,
                StaticControllerNodeId = c.StaticControllerNodeId,
                SucLastIndex = c.SucLastIndex,
                ControllerConfiguration = configuration,
                SucUpdateEntries = c.SucUpdateEntries,
                // Some controllers have no valid IDs here (zwave-js issue 6055).
                MaxNodeId = c.MaxNodeId == 0xFF ? c.LastNodeId : c.MaxNodeId,
                ReservedId = c.ReservedId == 0xFF ? (byte)0 : c.ReservedId,
                SystemState = c.SystemState ?? 0,
                PreferredRepeaters = c.PreferredRepeaters,
                IsListening = own.IsListening,
                OptionalFunctionality = own.OptionalFunctionality,
                GenericDeviceClass = own.GenericDeviceClass,
                SpecificDeviceClass = own.SpecificDeviceClass ?? 0,
                CommandClasses = new NvmCommandClasses { IncludedInsecurely = c.CommandClasses },
                ApplicationData = c.ApplicationData is { Length: > 0 } data ? TrimApplicationData(data, truncateApplicationData) : null,
            },
        };
    }

    // The 500 series has a fixed 2048 bytes. Keep the part that is in use.
    private static byte[] TrimApplicationData(byte[] data, bool truncate)
    {
        var start = 0;
        while (start < data.Length && data[start] == 0) start++;
        // Some controllers have bytes that were never written after the zeroes.
        if (start > 0)
            while (start < data.Length && data[start] == 0xFF) start++;
        var end = data.Length;
        while (end > start + 1 && data[end - 1] == 0) end--;
        var ret = data[start..Math.Max(start, end)];
        if (ret.Length <= MaxApplicationData700) return ret;
        return truncate
            ? ret[..MaxApplicationData700]
            : throw new NvmException(NvmFault.InvalidModel, $"The application data has {ret.Length} bytes, more than the {MaxApplicationData700} of the 700 series.");
    }

    private static Nvm500Model To500(NvmModel model)
    {
        var c = model.Controller;
        var joined = (c.ControllerConfiguration & FlagOnOtherNetwork) != 0;
        return new Nvm500Model
        {
            Nodes = model.Nodes,
            Controller = new Nvm500Controller
            {
                ProtocolVersion = c.ProtocolVersion,
                ApplicationVersion = c.ApplicationVersion,
                OwnHomeId = c.HomeId,
                LearnedHomeId = joined ? c.HomeId : null,
                // The 500 series has node ID 0 when it started the network.
                NodeId = joined ? NvmEntries.ToByte(c.NodeId, "node ID") : (byte)0,
                LastNodeId = c.LastNodeId,
                StaticControllerNodeId = NvmEntries.ToByte(c.StaticControllerNodeId, "SUC node ID"),
                SucLastIndex = c.SucLastIndex,
                ControllerConfiguration = c.ControllerConfiguration,
                SucUpdateEntries = c.SucUpdateEntries,
                MaxNodeId = c.MaxNodeId,
                ReservedId = c.ReservedId,
                SystemState = c.SystemState,
                WatchdogStarted = 0,
                PreferredRepeaters = c.PreferredRepeaters ?? [],
                RfConfig = new Nvm500RfConfig
                {
                    PowerLevelNormal = [255, 255, 255],
                    PowerLevelLow = [255, 255, 255],
                    PowerMode = 255,
                    PowerModeExtintEnable = 255,
                    PowerModeWutTimeout = uint.MaxValue,
                },
                CommandClasses = c.CommandClasses.IncludedInsecurely,
                ApplicationData = c.ApplicationData,
            },
        };
    }

    // ── Migration ───────────────────────────────────────────────────────────

    // One of the models is set, or none when the format is not known. Format is that of the protocol files, if known.
    private sealed record ParsedNvm(NvmModel? Model700, Nvm500Model? Model500, int? Format)
    {
        public bool IsUnknown => Model700 is null && Model500 is null;
        public int Series => Model500 is not null ? 500 : 700;
    }

    private static ParsedNvm ParseAny(byte[] nvm)
    {
        try
        {
            var model = Parse700(nvm);
            return new ParsedNvm(model, null, model.Format);
        }
        catch (NvmException ex) when (ex.Fault == NvmFault.InvalidFormat)
        {
            // Not a 700-series NVM; maybe a 500-series one.
            return new ParsedNvm(null, Parse500(nvm), null);
        }
        catch (Exception ex) when (ex is NvmException or PayloadTooShortException)
        {
            // A 700-series NVM, but its format is not supported or something is wrong with it.
            return new ParsedNvm(null, null, (ex as NvmException)?.ProtocolFileFormat);
        }
    }

    private static byte[] MigrateCore(byte[] sourceNvm, byte[] targetNvm, NvmMigrateOptions options)
    {
        var source = ParseAny(sourceNvm);
        var target = ParseAny(targetNvm);

        if (target is { IsUnknown: true, Format: > Nvm3Files.MaxProtocolFileFormat }
            && source.Format is { } sourceFormat and > 0 && sourceFormat <= target.Format
            && sourceNvm.Length == targetNvm.Length && options.PreserveAll)
            return sourceNvm; // the target's firmware is newer than we know, and it updates older 700-series formats itself

        if (source.IsUnknown && target.IsUnknown) return sourceNvm; // nothing to go by
        if (source.IsUnknown)
            throw new NvmException(NvmFault.NotSupported, $"The source NVM has an unsupported format, which cannot be restored on a {target.Series}-series NVM.");
        if (target.IsUnknown)
            throw new NvmException(NvmFault.NotSupported, $"The target NVM has an unsupported format; a {source.Series}-series NVM cannot be restored onto it.");

        if (source.Model700 is { } s && target.Model700 is { } t
            && sourceNvm.Length == targetNvm.Length && s.Meta!.SharedFileSystem == t.Meta!.SharedFileSystem
            && options.PreserveAll && FirmwareCanRead(s, t))
            return sourceNvm;

        // The application version always stays that of the target. Some controllers have a strange 255.x there.
        string targetVersion;
        if (target.Model700 is { } t7)
            targetVersion = NvmEntries.ParseVersion(t7.Controller.ApplicationVersion) >= BrokenVersion ? t7.Controller.ProtocolVersion : t7.Controller.ApplicationVersion;
        else
            targetVersion = target.Model500!.Controller.ApplicationVersion;

        if (source.Model500 is { } source500)
        {
            var c = source500.Controller with { ApplicationVersion = targetVersion };
            if (!options.PreserveApplicationData) c = c with { ApplicationData = null };
            if (!options.PreserveSucUpdateEntries) c = c with { SucUpdateEntries = [], SucLastIndex = 0xFF };
            source500 = source500 with { Controller = c, Nodes = Strip(source500.Nodes, options) };
            return target.Model500 is { } target500
                ? BuildFor(source500, target500)
                : BuildFor(To700(source500, truncateApplicationData: true), target.Model700!, targetVersion, keepRfConfig: false);
        }
        else
        {
            var source700 = source.Model700!;
            var c = source700.Controller with { ApplicationVersion = targetVersion };
            if (!options.PreserveApplicationData) c = c with { ApplicationData = null };
            if (!options.PreserveSucUpdateEntries) c = c with { SucUpdateEntries = [], SucLastIndex = 0xFF };
            source700 = source700 with { Controller = c, Nodes = Strip(source700.Nodes, options) };
            return target.Model500 is { } target500
                ? BuildFor(To500(source700), target500)
                : BuildFor(source700, target.Model700!, targetVersion, keepRfConfig: true);
        }
    }

    private static byte[] BuildFor(Nvm500Model model, Nvm500Model target) => Build500(
        model with { Meta = target.Meta, Controller = model.Controller with { RfConfig = target.Controller.RfConfig } },
        target.Controller.ProtocolVersion);

    // The 700 series tells the NVM formats apart by the application version.
    private static byte[] BuildFor(NvmModel model, NvmModel target, string targetVersion, bool keepRfConfig)
    {
        model = model with { Meta = target.Meta };
        if (!keepRfConfig) model = model with { Controller = model.Controller with { RfConfig = target.Controller.RfConfig } };
        return Build700(NormalizeControllerNode(model), targetVersion);
    }

    // Whether the firmware of the target reads the source as it is.
    private static bool FirmwareCanRead(NvmModel source, NvmModel target)
    {
        var sourceProtocol = NvmEntries.ParseVersion(source.Controller.ProtocolVersion);
        var targetProtocol = NvmEntries.ParseVersion(target.Controller.ProtocolVersion);
        var sourceApplication = NvmEntries.ParseVersion(source.Controller.ApplicationVersion);
        var targetApplication = NvmEntries.ParseVersion(target.Controller.ApplicationVersion);
        // The controller application must be an always listening static controller, see NormalizeControllerNode.
        return source.Controller is { IsListening: true, GenericDeviceClass: StaticController }
            // The firmware updates backups from older versions. It is not known since when; 7.16 surely does.
            && targetProtocol >= Sdk716 && targetProtocol >= sourceProtocol
            // The application version changes with every update, the protocol version only with the format. So this
            // shows whether the NVMs are in a consistent state.
            && targetApplication >= targetProtocol && sourceApplication >= sourceProtocol
            && sourceApplication < BrokenVersion && targetApplication < BrokenVersion
            && !HasShiftedApplicationVersion(source, sourceProtocol, sourceApplication);
    }

    // On some 800-series controllers the application version file is shifted by one byte: its format is then the major
    // protocol version, and its major version is near the minor protocol version.
    private static bool HasShiftedApplicationVersion(NvmModel model, Version protocol, Version application) =>
        model.Meta!.SharedFileSystem && model.ApplicationFileFormat == protocol.Major && Math.Abs(application.Major - protocol.Minor) <= 3;

    // With SDK 8.0 and newer the radio stops after one received frame unless the controller is marked as listening. SDK 8.1.2
    // and newer correct that themselves, but only for static controllers, which is the role this library takes too.
    private static NvmModel NormalizeControllerNode(NvmModel model)
    {
        var c = model.Controller with { IsListening = true };
        if (c.GenericDeviceClass != StaticController) c = c with { GenericDeviceClass = StaticController, SpecificDeviceClass = PcController };
        model = model with { Controller = c };

        var id = c.NodeId == 0 ? 1 : c.NodeId;
        if (model.Nodes.GetValueOrDefault(id) is not { Info: { } info } node) return model;
        info = info with { IsListening = true };
        if (info.GenericDeviceClass != StaticController) info = info with { GenericDeviceClass = StaticController, SpecificDeviceClass = PcController };
        return model with { Nodes = new Dictionary<int, NvmNode>(model.Nodes) { [id] = node with { Info = info } } };
    }

    private static Dictionary<int, NvmNode> Strip(IReadOnlyDictionary<int, NvmNode> nodes, NvmMigrateOptions options) =>
        nodes.ToDictionary(n => n.Key, n =>
        {
            var node = n.Value;
            if (node.IsVirtual || node.Info is not { } info) return node;
            if (!options.PreserveNeighbors) info = info with { Neighbors = [] };
            if (!options.PreserveSucUpdateEntries) info = info with { SucUpdateIndex = 0xFE };
            node = node with { Info = info };
            if (!options.PreserveRoutes) node = node with { AppRouteLock = false, LastWorkingRoute = null, NextToLastWorkingRoute = null };
            return options.PreserveSucUpdateEntries ? node : node with { SucPendingUpdate = false };
        });
}
