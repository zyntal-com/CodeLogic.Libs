using System.Diagnostics;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Library;

// Adding, removing and reading devices, the channel, and the map.
public sealed partial class ZigbeeNetwork
{
    private int _adding;
    private readonly HashSet<IeeeAddress> _withInstallCode = [];

    private ZigbeeNode? NodeOf(Device? device) => device?.Link is ZigbeeLink link && _driver?.Node(link.Node.Address) is { } node ? node : null;

    /// <inheritdoc/>
    protected override async Task<Result<AddedDevice>> AddAsync(AddDeviceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_driver is not { } driver) return NotConnected();
        if (Interlocked.Exchange(ref _adding, 1) != 0) return Error.Conflict(DeviceProtocolsErrors.Busy, "A device is being added or removed already.");
        var joined = new TaskCompletionSource<ZigbeeNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnNew(ZigbeeNode n) => joined.TrySetResult(n);
        void OnRead(ZigbeeNode n)
        {
            if (!joined.Task.IsCompletedSuccessfully || !ReferenceEquals(joined.Task.Result, n)) return;
            if (n.Reading is { State: ReadingState.Reading, Progress: > 0 }) request.Progress?.Invoke(AddDeviceStage.Reading);
            if (n.Reading is { State: ReadingState.Read or ReadingState.Failed or ReadingState.WaitingToWake }) ready.TrySetResult();
        }
        driver.NodeJoined += OnNew;
        driver.ReadingChanged += OnRead;
        try
        {
            request.Progress?.Invoke(AddDeviceStage.Waiting);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, driver.Stopping);
            limit.CancelAfter(request.Timeout);
            try
            {
                while (!joined.Task.IsCompleted)
                {
                    // A stick opens for four minutes at most: longer than that is in several parts.
                    var opened = await driver.PermitJoinAsync(254, limit.Token).ConfigureAwait(false);
                    if (opened.IsFailure) return opened.Error!;
                    await Task.WhenAny(joined.Task, Task.Delay(TimeSpan.FromSeconds(240), limit.Token)).ConfigureAwait(false);
                    limit.Token.ThrowIfCancellationRequested();
                }
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested)
            {
                if (!joined.Task.IsCompletedSuccessfully)
                    return cancellationToken.IsCancellationRequested ? Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped.")
                        : driver.Stopping.IsCancellationRequested ? NotConnected() : Error.Timeout(DeviceProtocolsErrors.Timeout, "No device was found in time.");
            }
            finally
            {
                // A join can arrive while cancellation or a failed permit is being handled.
                await CloseAsync().ConfigureAwait(false);
            }
            var node = await joined.Task.ConfigureAwait(false);
            request.Progress?.Invoke(AddDeviceStage.Joining);
            using var read = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, driver.Stopping, node.Gone.Token);
            read.CancelAfter(request.ReadTimeout);
            try { await ready.Task.WaitAsync(read.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            if (node.Gone.IsCancellationRequested) return Error.Conflict(DeviceProtocolsErrors.AddFailed, "The device joined, and left again at once. Reset it, and try once more nearer to the stick.");
            return new AddedDevice(LinkOf(node).Device, _withInstallCode.Contains(node.Address) ? DeviceSecurity.Authenticated : DeviceSecurity.Encrypted, false, node.IsReady);
        }
        finally
        {
            driver.NodeJoined -= OnNew;
            driver.ReadingChanged -= OnRead;
            Volatile.Write(ref _adding, 0);
        }

        async Task CloseAsync()
        {
            if (!driver.IsRunning) return;
            if (await driver.PermitJoinAsync(0, CancellationToken.None).ConfigureAwait(false) is { IsFailure: true } r) Log.Warning($"Zigbee {Name}: devices can still join for some minutes: {r.Error!.Message}");
        }
    }

    /// <inheritdoc/>
    protected override async Task<Result<AddedDevice>> ReplaceAsync(Device old, AddDeviceRequest request, CancellationToken cancellationToken)
    {
        if (NodeOf(old) is not { } gone) return NotHere();
        if (gone.IsOnline) return Error.Conflict(DeviceProtocolsErrors.Refused, $"{old.Name} still answers.");
        var added = await AddAsync(request, cancellationToken).ConfigureAwait(false);
        // The old one goes only when there is something in its place.
        if (added.IsSuccess) _driver?.Forget(gone);
        return added;
    }

    /// <summary>
    /// Lets a device join with the install code on its label, which is safer: nobody can listen while it joins. Call it before the device is added.
    /// </summary>
    /// <param name="code">The text of its QR code, or its address and its code with "|" between them.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public async Task<Result> AddInstallCodeAsync(string code, CancellationToken cancellationToken = default)
    {
        if (_driver is not { } driver) return NotConnected();
        var read = InstallCode.Read(code);
        if (read.IsFailure) return read.Error!;
        var added = await driver.Adapter.AddJoinKeyAsync(read.Value.Device, read.Value.Key, cancellationToken).ConfigureAwait(false);
        if (added.IsSuccess) _withInstallCode.Add(read.Value.Device);
        return added;
    }

    /// <inheritdoc/>
    /// <remarks>A Zigbee device tells that it leaves when it is reset.</remarks>
    public override async Task<Result<string?>> RemoveDeviceAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (_driver is not { } driver) return NotConnected();
        if (Interlocked.Exchange(ref _adding, 1) != 0) return Error.Conflict(DeviceProtocolsErrors.Busy, "A device is being added or removed already.");
        var names = Devices.ToDictionary(d => d.Address, d => d.Name);
        var left = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLeft(ZigbeeNode n) => left.TrySetResult(names.GetValueOrDefault(n.Address.ToString()));
        driver.NodeLeft += OnLeft;
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, driver.Stopping);
            return Result<string?>.Success(await left.Task.WaitAsync(timeout ?? TimeSpan.FromMinutes(1), stop.Token).ConfigureAwait(false));
        }
        catch (TimeoutException) { return Error.Timeout(DeviceProtocolsErrors.Timeout, "No device was reset in time."); }
        catch (OperationCanceledException) { return cancellationToken.IsCancellationRequested ? Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped.") : NotConnected(); }
        finally
        {
            driver.NodeLeft -= OnLeft;
            Volatile.Write(ref _adding, 0);
        }
    }

    /// <inheritdoc/>
    public override Task<Result> RemoveDeadDeviceAsync(Device device, CancellationToken cancellationToken = default)
    {
        if (_driver is not { } driver) return Task.FromResult<Result>(NotConnected());
        if (NodeOf(device) is not { } node) return Task.FromResult<Result>(NotHere());
        if (node.IsOnline) return Task.FromResult<Result>(Error.Conflict(DeviceProtocolsErrors.RemoveFailed, $"{device.Name} still answers. Tell it to leave, or reset it."));
        driver.Forget(node);
        return Task.FromResult(Result.Success());
    }

    /// <summary>Tells a device to leave the network. Nobody has to touch it. One that sleeps must be awake.</summary>
    /// <param name="device">The device.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public Task<Result> RemoveDeviceAsync(Device device, CancellationToken cancellationToken = default) =>
        _driver is not { } driver ? Task.FromResult<Result>(NotConnected()) : NodeOf(device) is { } node ? driver.LeaveAsync(node, cancellationToken) : Task.FromResult<Result>(NotHere());

    /// <inheritdoc/>
    public override Task<Result> RefreshDeviceAsync(Device device, CancellationToken cancellationToken = default) => NodeOf(device) is { } node ? LinkOf(node).RefreshStatesAsync(cancellationToken) : Task.FromResult<Result>(NotHere());

    /// <inheritdoc/>
    public override Result ReadDevices(IReadOnlyList<Device>? devices = null)
    {
        if (_driver is not { } driver) return NotConnected();
        List<ZigbeeNode> nodes = [];
        foreach (var d in devices ?? Devices)
        {
            if (NodeOf(d) is not { } node) return NotHere();
            if (node.Reading is not { IsRunning: true }) nodes.Add(node);
        }
        foreach (var n in nodes)
        {
            n.ReadAgain = true;
            n.Reading = new DeviceReading(ReadingState.Queued);
            OnReading(LinkOf(n));
        }
        foreach (var n in nodes.Where(n => n.IsSleeping)) _ = driver.InterviewAsync(n, driver.Stopping);
        _ = Task.Run(async () =>
        {
            foreach (var n in nodes.Where(n => !n.IsSleeping)) await driver.InterviewAsync(n, driver.Stopping).ConfigureAwait(false);
        });
        return Result.Success();
    }

    // ── The radio ───────────────────────────────────────────────────────────

    /// <summary>Moves the whole network to another channel. Devices that sleep follow when they wake up; a few never do and must be added again.</summary>
    /// <param name="channel">11 to 26.</param>
    /// <param name="cancellationToken">Stops waiting; the network moves all the same.</param>
    public async Task<Result> ChangeChannelAsync(int channel, CancellationToken cancellationToken = default)
    {
        if (channel is < ZigbeeIds.FirstChannel or > ZigbeeIds.LastChannel) return Error.Validation(DeviceProtocolsErrors.Invalid, $"The channel must be between 11 and 26, got {channel}.");
        if (_driver is not { } driver || _backup is not { } now) return NotConnected();
        if (now.Channel == channel) return Result.Success();
        var id = (byte)(now.UpdateId + 1);
        Log.Info($"Zigbee {Name}: moving from channel {now.Channel} to {channel}");
        var sent = await driver.Adapter.SendZdoAsync(new ZdoMessage(ZigbeeIds.Everyone, ZdoClusters.NetworkUpdate, ZdoMessages.ChangeChannel(channel, id)), cancellationToken).ConfigureAwait(false);
        if (sent.IsFailure) return sent;
        // Everyone hears it first, and goes together some seconds later.
        await Task.Delay(TimeSpan.FromSeconds(12 * DriverOptions.PauseFactor), DriverOptions.Time, cancellationToken).ConfigureAwait(false);
        _backup = now with { Channel = channel, UpdateId = id };
        var saved = await SaveBackupAsync(driver, cancellationToken).ConfigureAwait(false);
        return saved.IsSuccess && _backup.Channel != channel ? Error.Conflict(DeviceProtocolsErrors.Refused, $"The stick is still on channel {_backup.Channel}.") : saved;
    }

    /// <summary>Turns off or on several devices at once, with a number that they all know: see <see cref="ZigbeeDriver.CommandGroupAsync"/>.</summary>
    /// <param name="group">The number of the group, 1 to 65527.</param>
    /// <param name="devices">The devices.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The devices that did not take it, and why.</returns>
    public async Task<Result<IReadOnlyDictionary<string, string>>> SetGroupAsync(ushort group, IReadOnlyList<Device> devices, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(devices);
        if (_driver is not { } driver) return NotConnected();
        if (group is 0 or > 0xFFF7) return Error.Validation(DeviceProtocolsErrors.Invalid, "The number of a group must be between 1 and 65527.");
        Dictionary<string, string> failed = [];
        foreach (var d in devices)
        {
            if (NodeOf(d) is not { } node) return NotHere();
            if (node.EndpointWith(0x0004) is not { } e) { failed[d.Address] = "It cannot be in a group."; continue; }
            var r = await driver.CommandAsync(node, e.Id, 0x0004, Zcl.ZclClusters.GenGroups.Command("add"), new Dictionary<string, object?> { ["groupid"] = group, ["groupname"] = "" }, null, cancellationToken).ConfigureAwait(false);
            if (r.IsFailure) failed[d.Address] = r.Error!.Message;
            // 0x8A: it is in the group already.
            else if (r.Value?.Number("status") is { } status and not (0 or 0x8A)) failed[d.Address] = $"It refused ({(Zcl.ZclStatus)status}).";
        }
        return failed;
    }

    // ── The map ─────────────────────────────────────────────────────────────

    private volatile IReadOnlyDictionary<ushort, IReadOnlyList<NeighborEntry>> _neighbors = new Dictionary<ushort, IReadOnlyList<NeighborEntry>>();
    private volatile IReadOnlyDictionary<ushort, IReadOnlyList<RouteEntry>> _routes = new Dictionary<ushort, IReadOnlyList<RouteEntry>>();
    private DateTimeOffset? _mapAt;

    /// <inheritdoc/>
    public override bool HasMap => true;

    /// <inheritdoc/>
    public override async Task<Result> RefreshMapAsync(CancellationToken cancellationToken = default)
    {
        if (_driver is not { } driver) return NotConnected();
        Dictionary<ushort, IReadOnlyList<NeighborEntry>> neighbors = [];
        Dictionary<ushort, IReadOnlyList<RouteEntry>> routes = [];
        // Only those that pass on messages know others. One after the other: it is much for the radio.
        foreach (var (at, device) in driver.Nodes.Where(n => n.Kind == NodeKind.Router && n.IsOnline).Select(n => (n.NetworkAddress, n.Address)).Prepend((ZigbeeIds.Coordinator, driver.Info.Address)).ToList())
        {
            var heard = await TableAsync(ZdoClusters.NeighborTable, ZdoMessages.ReadNeighbors).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped.");
            if (heard is not null) neighbors[at] = heard;
            if (heard is not null && await TableAsync(ZdoClusters.RoutingTable, ZdoMessages.ReadRoutes).ConfigureAwait(false) is { } ways) routes[at] = ways;

            async Task<IReadOnlyList<T>?> TableAsync<T>(ushort cluster, Func<ReadOnlyMemory<byte>, (int Total, IReadOnlyList<T> Entries)> readTable)
            {
                List<T> all = [];
                for (var tries = 0; tries < 64; tries++)
                {
                    try
                    {
                        var part = await driver.ZdoAsync(at, device, cluster, ZdoMessages.Table((byte)all.Count), cancellationToken).ConfigureAwait(false);
                        if (part.IsFailure) { Log.Debug($"Zigbee {Name}: {device} did not tell a table: {part.Error!.Message}"); return all.Count > 0 ? all : null; }
                        var (total, entries) = readTable(part.Value!);
                        all.AddRange(entries);
                        if (entries.Count == 0 || all.Count >= total) break;
                    }
                    catch (Exception ex) when (ex is ZigbeeFormatException or OperationCanceledException) { return all.Count > 0 ? all : null; }
                }
                return all;
            }
        }
        if (neighbors.Count == 0) return Error.Unavailable(DeviceProtocolsErrors.Unreachable, "Nobody told whom it hears.");
        (_neighbors, _routes, _mapAt) = (neighbors, routes, driver.Now);
        return Result.Success();
    }

    /// <inheritdoc/>
    public override Result<NetworkMap> GetMap()
    {
        if (_driver is not { } driver) return NotConnected();
        const string stick = "0x0000000000000000";
        var (neighbors, routes) = (_neighbors, _routes);
        string? AddressOf(ushort node) => node == ZigbeeIds.Coordinator ? stick : driver.Node(node)?.Address.ToString();

        // The way to the stick: an end device goes through its parent, a router through the next one in its table.
        Dictionary<ushort, ushort> next = [];
        foreach (var (parent, list) in neighbors) foreach (var child in list.Where(n => n is { Kind: NodeKind.EndDevice, Relationship: 1 })) next[child.Node] = parent;
        foreach (var (router, list) in routes) if (router != 0 && list.FirstOrDefault(r => r is { Destination: ZigbeeIds.Coordinator, IsActive: true }) is { } way) next[router] = way.NextHop;
        foreach (var n in neighbors.GetValueOrDefault(ZigbeeIds.Coordinator) ?? []) if (n.Kind == NodeKind.Router) next.TryAdd(n.Node, ZigbeeIds.Coordinator);
        int? HopsOf(ushort node)
        {
            var hops = 0;
            for (var at = node; at != ZigbeeIds.Coordinator; hops++) if (hops > 30 || !next.TryGetValue(at, out at)) return null;
            return hops;
        }
        // How well the next one on the way hears it.
        byte? QualityOf(ZigbeeNode n) => next.TryGetValue(n.NetworkAddress, out var via) && neighbors.GetValueOrDefault(via)?.FirstOrDefault(e => e.Node == n.NetworkAddress) is { } heard ? heard.LinkQuality : n.LinkQuality;

        List<MapNode> nodes = [new(stick, "Controller") { IsController = true, IsRepeater = true, Hops = 0 }];
        List<MapFinding> findings = [];
        List<int> scores = [];
        foreach (var n in driver.Nodes.OrderBy(n => n.Address))
        {
            var (address, name) = (n.Address.ToString(), LinkOf(n).Device.Name);
            int? score = !n.IsOnline ? 0 : QualityOf(n) is { } q ? Math.Min(100, q * 100 / 200) : null;
            if (score is { } s) scores.Add(s);
            nodes.Add(new MapNode(address, name)
            {
                IsRepeater = n.Kind == NodeKind.Router, IsSleeping = n.IsSleeping, IsOnline = n.IsOnline, Hops = HopsOf(n.NetworkAddress), Score = score, Signal = n.Signal, LastSeen = n.LastSeen,
            });
            if (!n.IsOnline) findings.Add(new("offline", MapSeverity.Problem, [address], $"{name} does not answer", n.IsSleeping ? "Nothing was heard of it for more than a day. Its battery may be empty." : "It has no power, or it cannot reach the network.", MapAction.CheckPower));
            else if (score < 20) findings.Add(new("weak", MapSeverity.Warning, [address], $"{name} is hard to hear", "Messages get lost now and then. A plug or a lamp between them passes them on.", MapAction.AddRepeater));
        }
        List<MapLink> links = [];
        foreach (var (from, to) in next) if (AddressOf(from) is { } a && AddressOf(to) is { } b) links.Add(new MapLink(MapLinkKind.Route, b, a));
        HashSet<(string, string)> seen = [.. links.Select(l => Pair(l.From, l.To))];
        foreach (var (at, list) in neighbors) foreach (var n in list) if (AddressOf(at) is { } a && AddressOf(n.Node) is { } b && seen.Add(Pair(a, b))) links.Add(new MapLink(MapLinkKind.Neighbor, a, b));
        if (_mapAt is null && driver.Nodes.Count > 0) findings.Add(new("not_read", MapSeverity.Info, [], "The map was not read yet", "Only the devices themselves know whom they hear. Read the map to see it.", MapAction.Refresh));
        if (driver.Nodes.Count > 4 && !driver.Nodes.Any(n => n.Kind == NodeKind.Router)) findings.Add(new("no_repeaters", MapSeverity.Warning, [], "Nothing passes on messages", "All devices sleep, so each must reach the stick itself. Plugs and lamps make the network larger.", MapAction.AddRepeater));
        return new NetworkMap(_mapAt ?? driver.Now, scores.Count == 0 ? null : (int)scores.Average(), nodes, links, [.. findings.OrderByDescending(f => f.Severity)]);

        static (string, string) Pair(string a, string b) => string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);
    }

    /// <inheritdoc/>
    public override async Task<Result<LinkTest>> TestLinkAsync(Device device, CancellationToken cancellationToken = default)
    {
        if (NodeOf(device) is not { } node) return NotHere();
        const int count = 5;
        List<int> times = [];
        for (var i = 0; i < count; i++)
        {
            var clock = Stopwatch.StartNew();
            var r = await LinkOf(node).PingAsync(cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped.");
            if (r.IsSuccess) times.Add((int)clock.ElapsedMilliseconds);
        }
        return new LinkTest(count, times.Count, times.Count == 0 ? null : (int)times.Average(), node.Signal);
    }

    /// <inheritdoc/>
    /// <remarks>Zigbee devices find new ways by themselves, all the time.</remarks>
    public override Task<Result<RepairResult>> RepairAsync(IReadOnlyList<Device>? devices = null, IProgress<RepairProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<Result<RepairResult>>(Error.Validation(DeviceProtocolsErrors.NotSupported, "Zigbee devices find new ways by themselves. Give them some hours after something was moved."));
}
