using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>The route the controller tries first to reach a node.</summary>
/// <remarks>Ported from the return value of zwave-js <c>ZWaveNetwork.getPriorityRoute</c>.</remarks>
/// <param name="RouteKind">Which route it is: the application's priority route, or the last (or next to last) working route.</param>
/// <param name="Repeaters">The repeaters, nearest to the controller first; empty for a direct route.</param>
/// <param name="RouteSpeed">The data rate.</param>
public sealed record PriorityRoute(RouteKind RouteKind, IReadOnlyList<byte> Repeaters, ZWaveDataRate RouteSpeed);

/// <summary>
/// Network maintenance: neighbor updates, return routes and priority routes, rebuilding a node's routes, the SUC role,
/// failed-node checks and replacement, hard reset and learn mode (joining another network).
/// </summary>
/// <remarks>
/// Ported from zwave-js <c>controller/Controller.ts</c>: <c>discoverNodeNeighbors</c>, <c>getNodeNeighbors</c>,
/// <c>assignReturnRoutes</c>, <c>deleteReturnRoutes</c>, <c>assignSUCReturnRoutes</c>, <c>deleteSUCReturnRoutes</c>,
/// <c>assignPriorityReturnRoute</c>, <c>assignPrioritySUCReturnRoute</c>, <c>setPriorityRoute</c>,
/// <c>removePriorityRoute</c>, <c>getPriorityRoute</c>, <c>rebuildNodeRoutes</c>, <c>configureSUC</c>,
/// <c>isFailedNode</c>, <c>replaceFailedNode</c>, <c>hardReset</c>, <c>beginJoiningNetwork</c>,
/// <c>stopJoiningNetwork</c> and <c>handleLearnModeCallback</c>. zwave-js caches assigned priority and custom routes;
/// that cache is not ported. Operations that change the network take the same lock as inclusion and exclusion, so they
/// fail with <see cref="DeviceProtocolsErrors.Busy"/> while another one runs; read-only queries do not.
/// </remarks>
public sealed partial class ZWaveDriver
{
    // zwave-js rebuildNodeRoutes: each step is tried up to five times.
    private const int RebuildAttempts = 5;

    private readonly Lock _learnModeLock = new();
    private LearnModeIntent? _learnMode;
    private bool _learnModeStopping;

    /// <summary>The controller joined another network (learn mode completed). The argument is its new node ID.</summary>
    /// <remarks>
    /// The driver has forgotten all nodes of the old network by then, read the new home ID and node list, and finished the key
    /// exchange. <see cref="JoinNetworkFinished"/> tells more.
    /// </remarks>
    public event Action<ushort>? NetworkJoined;

    /// <summary>Joining another network failed (learn mode reported failure).</summary>
    public event Action? JoiningNetworkFailed;

    /// <summary>
    /// The controller left the network it had joined (learn mode completed). It is its own network again by then, with a new home
    /// ID and the keys of <see cref="ZWaveDriverOptions.NetworkKeys"/>, and the driver has forgotten all nodes.
    /// </summary>
    public event Action? NetworkLeft;

    /// <summary>Leaving the network failed (learn mode reported failure).</summary>
    public event Action? LeavingNetworkFailed;

    /// <summary>Whether the controller is in learn mode, waiting to join another network.</summary>
    public bool IsJoiningNetwork
    {
        get
        {
            lock (_learnModeLock) return _learnMode is LearnModeIntent.Inclusion;
        }
    }

    /// <summary>Whether the controller is in learn mode, waiting to leave its network.</summary>
    public bool IsLeavingNetwork
    {
        get
        {
            lock (_learnModeLock) return _learnMode is LearnModeIntent.NetworkWideExclusion;
        }
    }

    // ── Neighbors ───────────────────────────────────────────────────────────

    /// <summary>
    /// Asks a node to rediscover its neighbors. This takes a while (76 s and more, depending on the network size) and
    /// blocks the controller meanwhile. Afterwards, <see cref="GetNodeNeighborsAsync"/> returns the new list.
    /// </summary>
    /// <remarks>Ported from zwave-js <c>discoverNodeNeighbors</c>.</remarks>
    public async Task<Result> RequestNodeNeighborUpdateAsync(ushort nodeId, CancellationToken cancellationToken = default)
    {
        if (!await _networkLock.WaitAsync(0, cancellationToken).ConfigureAwait(false)) return Busy();
        try
        {
            return await RequestNodeNeighborUpdateCoreAsync(nodeId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _networkLock.Release();
        }
    }

    private async Task<Result> RequestNodeNeighborUpdateCoreAsync(ushort nodeId, CancellationToken ct)
    {
        if (nodeId == Context.OwnNodeId)
            return Error.Validation(DeviceProtocolsErrors.Invalid, "Discovering neighbors for the controller itself is not possible.");
        // Controllers take longer, so zwave-js assumes the worst case.
        var r = await Host.SendAsync(new RequestNodeNeighborUpdateRequest(nodeId, NeighborDiscoveryTimeout(NodeType.Controller)), ct)
            .ConfigureAwait(false);
        if (r.IsFailure && r.Error!.Code == DeviceProtocolsErrors.Unreachable)
            return Error.Conflict(ZWaveErrors.NeighborUpdateFailed, $"Node {nodeId} could not update its neighbor list.");
        if (r.IsFailure) return r.Error!;
        _log.Info($"Z-Wave: node {nodeId} updated its neighbor list");
        if (_nodes.TryGetValue(nodeId, out var updated))
        {
            updated.RoutesChangedByUsAt = DateTimeOffset.UtcNow;
            updated.MoveSuspicion = null;
        }
        return Result.Success();
    }

    /// <summary>The neighbor discovery timeout for the current network (zwave-js <c>computeNeighborDiscoveryTimeout</c>).</summary>
    private TimeSpan NeighborDiscoveryTimeout(NodeType nodeType)
    {
        var classic = _nodes.Values.Where(n => !n.IsLongRange).ToList();
        return NeighborDiscovery.Timeout(
            classic.Count(n => n.Protocol?.IsListening == true),
            classic.Count(n => n.Protocol is { FrequentListening: not FrequentListening.No }),
            classic.Count,
            nodeType);
    }

    /// <summary>The neighbors of a node, as the controller knows them (no radio traffic).</summary>
    /// <param name="nodeId">The node. Long Range nodes have no neighbors.</param>
    /// <param name="onlyRepeaters">Leave out neighbors that cannot repeat.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <remarks>Ported from zwave-js <c>getNodeNeighbors</c>.</remarks>
    public async Task<Result<IReadOnlyList<ushort>>> GetNodeNeighborsAsync(ushort nodeId, bool onlyRepeaters = false,
        CancellationToken cancellationToken = default)
    {
        if (NodeIds.IsLongRange(nodeId)) return LongRange(nodeId);
        var r = await Host.SendAsync(new GetRoutingInfoRequest(nodeId, removeNonRepeaters: onlyRepeaters), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return Result<IReadOnlyList<ushort>>.Success(r.Value!.NodeIds);
    }

    // ── Return routes ───────────────────────────────────────────────────────

    /// <summary>
    /// Lets the controller compute and assign up to four return routes from a node to another end node.
    /// For routes to the controller use <see cref="AssignSucReturnRoutesAsync"/>.
    /// </summary>
    /// <remarks>Ported from zwave-js <c>assignReturnRoutes</c>.</remarks>
    public Task<Result> AssignReturnRoutesAsync(ushort nodeId, ushort destinationNodeId, CancellationToken cancellationToken = default) =>
        WithNetworkLockAsync(ct => AssignReturnRoutesCoreAsync(nodeId, destinationNodeId, ct), cancellationToken);

    private async Task<Result> AssignReturnRoutesCoreAsync(ushort nodeId, ushort destinationNodeId, CancellationToken ct)
    {
        if (NodeIds.IsLongRange(nodeId)) return LongRange(nodeId);
        if (NodeIds.IsLongRange(destinationNodeId)) return LongRange(destinationNodeId);
        if (destinationNodeId == Context.OwnNodeId)
            return Error.Validation(DeviceProtocolsErrors.Invalid, "Return routes to the controller are assigned with AssignSucReturnRoutesAsync.");
        if (nodeId == destinationNodeId)
            return Error.Validation(DeviceProtocolsErrors.Invalid, "The source and destination node must not be identical.");
        _log.Debug($"Z-Wave: assigning return routes from node {nodeId} to node {destinationNodeId}");
        return await RouteCommandAsync(new AssignReturnRouteRequest(nodeId, destinationNodeId), nodeId, "assign return routes", ct).ConfigureAwait(false);
    }

    /// <summary>Deletes all return routes of a node to other end nodes, priority return routes included.</summary>
    /// <remarks>Ported from zwave-js <c>deleteReturnRoutes</c>.</remarks>
    public Task<Result> DeleteReturnRoutesAsync(ushort nodeId, CancellationToken cancellationToken = default) =>
        WithNetworkLockAsync(ct => DeleteReturnRoutesCoreAsync(nodeId, ct), cancellationToken);

    private async Task<Result> DeleteReturnRoutesCoreAsync(ushort nodeId, CancellationToken ct)
    {
        if (NodeIds.IsLongRange(nodeId)) return LongRange(nodeId);
        _log.Debug($"Z-Wave: deleting the return routes of node {nodeId}");
        return await RouteCommandAsync(new DeleteReturnRouteRequest(nodeId), nodeId, "delete return routes", ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Lets the controller assign up to four return routes from a node to the SUC (this controller). The node's existing
    /// SUC return routes are deleted first, which also clears a priority SUC return route.
    /// </summary>
    /// <remarks>Ported from zwave-js <c>assignSUCReturnRoutes</c>.</remarks>
    public Task<Result> AssignSucReturnRoutesAsync(ushort nodeId, CancellationToken cancellationToken = default) =>
        WithNetworkLockAsync(ct => AssignSucReturnRoutesCoreAsync(nodeId, ct), cancellationToken);

    private async Task<Result> AssignSucReturnRoutesCoreAsync(ushort nodeId, CancellationToken ct)
    {
        if (NodeIds.IsLongRange(nodeId)) return LongRange(nodeId);
        _log.Debug($"Z-Wave: assigning SUC return routes to node {nodeId}");
        // As zwave-js: delete first (result ignored), then assign a fresh set.
        await DeleteSucReturnRoutesCoreAsync(nodeId, ct).ConfigureAwait(false);
        return await RouteCommandAsync(new AssignSucReturnRouteRequest(nodeId), nodeId, "assign SUC return routes", ct).ConfigureAwait(false);
    }

    /// <summary>Deletes a node's return routes to the SUC (this controller).</summary>
    /// <remarks>Ported from zwave-js <c>deleteSUCReturnRoutes</c>.</remarks>
    public Task<Result> DeleteSucReturnRoutesAsync(ushort nodeId, CancellationToken cancellationToken = default) =>
        WithNetworkLockAsync(ct => DeleteSucReturnRoutesCoreAsync(nodeId, ct), cancellationToken);

    private async Task<Result> DeleteSucReturnRoutesCoreAsync(ushort nodeId, CancellationToken ct)
    {
        if (NodeIds.IsLongRange(nodeId)) return LongRange(nodeId);
        return await RouteCommandAsync(new DeleteSucReturnRouteRequest(nodeId), nodeId, "delete SUC return routes", ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Assigns a fixed (priority) return route from a node to another end node: the node always tries it first.
    /// </summary>
    /// <param name="nodeId">The node that gets the route.</param>
    /// <param name="destinationNodeId">Where the route leads (not the controller: use <see cref="AssignPrioritySucReturnRouteAsync"/>).</param>
    /// <param name="repeaters">Up to four repeaters, nearest to the node first; empty for a direct route.</param>
    /// <param name="routeSpeed">The data rate of the route.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <remarks>Ported from zwave-js <c>assignPriorityReturnRoute</c>.</remarks>
    public Task<Result> AssignPriorityReturnRouteAsync(ushort nodeId, ushort destinationNodeId, IReadOnlyList<ushort> repeaters,
        ZWaveDataRate routeSpeed, CancellationToken cancellationToken = default)
    {
        if (destinationNodeId == Context.OwnNodeId)
            return Task.FromResult<Result>(Error.Validation(DeviceProtocolsErrors.Invalid,
                "Priority return routes to the controller are assigned with AssignPrioritySucReturnRouteAsync."));
        if (!TryBuild(() => new AssignPriorityReturnRouteRequest(nodeId, destinationNodeId, repeaters, routeSpeed), out var request, out var invalid))
            return Task.FromResult<Result>(invalid!);
        return WithNetworkLockAsync(ct => RouteCommandAsync(request!, nodeId, "assign a priority return route", ct), cancellationToken);
    }

    /// <summary>Assigns a fixed (priority) return route from a node to the SUC (this controller).</summary>
    /// <param name="nodeId">The node that gets the route.</param>
    /// <param name="repeaters">Up to four repeaters, nearest to the node first; empty for a direct route.</param>
    /// <param name="routeSpeed">The data rate of the route.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <remarks>Ported from zwave-js <c>assignPrioritySUCReturnRoute</c>.</remarks>
    public Task<Result> AssignPrioritySucReturnRouteAsync(ushort nodeId, IReadOnlyList<ushort> repeaters, ZWaveDataRate routeSpeed,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuild(() => new AssignPrioritySucReturnRouteRequest(nodeId, repeaters, routeSpeed), out var request, out var invalid))
            return Task.FromResult<Result>(invalid!);
        return WithNetworkLockAsync(ct => RouteCommandAsync(request!, nodeId, "assign a priority SUC return route", ct), cancellationToken);
    }

    // zwave-js handleRouteAssignmentTransmitReport: only a transmit status of OK counts as success.
    private async Task<Result> RouteCommandAsync(ReturnRouteRequestBase request, ushort nodeId, string what, CancellationToken ct)
    {
        var r = await Host.SendAsync(request, ct).ConfigureAwait(false);
        if (r.IsFailure && r.Error!.Code is DeviceProtocolsErrors.Unreachable or DeviceProtocolsErrors.Refused)
            return Error.Conflict(ZWaveErrors.RouteFailed, $"Could not {what} for node {nodeId}: {r.Error.Message}");
        if (r.IsFailure) return r.Error!;
        var status = r.Value!.TransmitStatus;
        if (status == TransmitStatus.Ok) return Result.Success();
        if (status == TransmitStatus.NoRoute) _log.Warning($"Z-Wave: route resolution for node {nodeId} failed");
        return Error.Conflict(ZWaveErrors.RouteFailed, $"Could not {what} for node {nodeId} ({status}).");
    }

    // ── Priority routes (controller → node) ─────────────────────────────────

    /// <summary>Sets the route the controller always tries first to reach a node.</summary>
    /// <param name="destinationNodeId">The node.</param>
    /// <param name="repeaters">Up to four repeaters, nearest to the controller first; empty for a direct route.</param>
    /// <param name="routeSpeed">The data rate of the route.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <remarks>
    /// Ported from zwave-js <c>setPriorityRoute</c>. 7.xx firmwares (up to at least 7.19.2) leave the result byte out of
    /// the response when node IDs are 16 bits wide, so with 16-bit node IDs the controller is switched to 8 bits for
    /// this command and back afterwards, as zwave-js does.
    /// </remarks>
    public async Task<Result> SetPriorityRouteAsync(ushort destinationNodeId, IReadOnlyList<ushort> repeaters, ZWaveDataRate routeSpeed,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuild(() => new SetPriorityRouteRequest(destinationNodeId, repeaters, routeSpeed), out var request, out var invalid)) return invalid!;
        if (!await _networkLock.WaitAsync(0, cancellationToken).ConfigureAwait(false)) return Busy();
        try
        {
            var switched = Host.Context.NodeIdType == NodeIdType.Long
                && await TrySetNodeIdTypeAsync(NodeIdType.Short, cancellationToken).ConfigureAwait(false);
            try
            {
                return PriorityRouteAnswer(await Host.SendAsync(request!, cancellationToken).ConfigureAwait(false), destinationNodeId, "set");
            }
            finally
            {
                if (switched) await TrySetNodeIdTypeAsync(NodeIdType.Long, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _networkLock.Release();
        }
    }

    /// <summary>Removes the priority route to a node, so the controller picks routes on its own again.</summary>
    /// <remarks>Ported from zwave-js <c>removePriorityRoute</c>.</remarks>
    public Task<Result> RemovePriorityRouteAsync(ushort destinationNodeId, CancellationToken cancellationToken = default) =>
        WithNetworkLockAsync(async ct =>
            PriorityRouteAnswer(await Host.SendAsync(new SetPriorityRouteRequest(destinationNodeId), ct).ConfigureAwait(false), destinationNodeId, "remove"),
            cancellationToken);

    private static Result PriorityRouteAnswer(Result<SetPriorityRouteResponse> r, ushort nodeId, string what)
    {
        if (r.IsFailure && r.Error!.Code == DeviceProtocolsErrors.Refused)
            return Error.Conflict(ZWaveErrors.RouteFailed, $"The controller did not {what} the priority route to node {nodeId}.");
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <summary>
    /// The route the controller tries first to reach a node: the priority route when one is set, else the last (or next
    /// to last) working route. Null when the controller knows no route yet.
    /// </summary>
    /// <remarks>Ported from zwave-js <c>getPriorityRoute</c>.</remarks>
    public async Task<Result<PriorityRoute?>> GetPriorityRouteAsync(ushort destinationNodeId, CancellationToken cancellationToken = default)
    {
        var r = await Host.SendAsync(new GetPriorityRouteRequest(destinationNodeId), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        var answer = r.Value!;
        return answer.RouteKind == RouteKind.None || answer.Repeaters is null || answer.RouteSpeed is null
            ? Result<PriorityRoute?>.Success(null)
            : new PriorityRoute(answer.RouteKind, answer.Repeaters, answer.RouteSpeed.Value);
    }

    private async Task<bool> TrySetNodeIdTypeAsync(NodeIdType type, CancellationToken ct)
    {
        if (Identity is { } id && !id.SupportedSetupCommands.Contains(SerialApiSetupCommand.SetNodeIdType)) return false;
        var r = await Host.SendAsync(new SerialApiSetupSetNodeIdTypeRequest(type), ct).ConfigureAwait(false);
        if (r.IsFailure)
        {
            _log.Debug($"Z-Wave: switching to {type} node IDs failed: {r.Error!.Message}");
            return false;
        }
        Host.Context.NodeIdType = type;
        Context.NodeIdType = type;
        return true;
    }

    // ── Rebuilding routes ───────────────────────────────────────────────────

    /// <summary>
    /// Rebuilds the routes of one node: it updates its neighbor list, gets fresh return routes to the SUC (this
    /// controller), loses all other return routes (and with them any priority return route), and then gets new return
    /// routes to each of <paramref name="associatedNodeIds"/>.
    /// </summary>
    /// <param name="nodeId">The node. Not the controller and not a Long Range node.</param>
    /// <param name="associatedNodeIds">
    /// The node's association destinations, which need return routes. zwave-js reads them from its association store;
    /// pass them here (the controller, the node itself and unknown nodes are skipped).
    /// </param>
    /// <param name="cancellationToken">Cancels the process between steps.</param>
    /// <remarks>
    /// Ported from zwave-js <c>rebuildNodeRoutes</c>: the neighbor update and the deletion are tried up to five times
    /// each and fail the process; a return route to a destination that cannot be assigned after five attempts is logged
    /// and skipped. A node known to be dead is pinged first. zwave-js also waits for sleeping nodes to wake up; here the
    /// caller does that (<see cref="WaitForWakeUpAsync"/>).
    /// </remarks>
    public Task<Result> RebuildNodeRoutesAsync(ushort nodeId, IEnumerable<ushort>? associatedNodeIds = null,
        CancellationToken cancellationToken = default) =>
        RebuildNodeRoutesResumableAsync(nodeId, associatedNodeIds, new RebuildState(), cancellationToken);

    /// <summary>How far a route rebuild got, so a node that fell asleep half way can continue at its next wake-up.</summary>
    internal sealed class RebuildState
    {
        /// <summary>0 nothing done, 1 neighbours updated, 2 SUC return routes assigned, 3 return routes deleted.</summary>
        public int Stage { get; set; }
    }

    /// <summary>The rebuild of <see cref="RebuildNodeRoutesAsync"/>, skipping the steps <paramref name="state"/> says are done.</summary>
    internal async Task<Result> RebuildNodeRoutesResumableAsync(ushort nodeId, IEnumerable<ushort>? associatedNodeIds, RebuildState state,
        CancellationToken cancellationToken)
    {
        if (nodeId == Context.OwnNodeId)
            return Error.Validation(DeviceProtocolsErrors.Invalid, "Rebuilding routes for the controller itself is not possible.");
        if (NodeIds.IsLongRange(nodeId)) return LongRange(nodeId);
        if (!await _networkLock.WaitAsync(0, cancellationToken).ConfigureAwait(false)) return Busy();
        try
        {
            if (_nodes.TryGetValue(nodeId, out var node) && (node.Status == NodeStatus.Dead || (node.Status == NodeStatus.Asleep && node.InterviewStage <= InterviewStage.ProtocolInfo))
                && !await PingNodeAsync(nodeId, cancellationToken).ConfigureAwait(false))
                return Error.Conflict(ZWaveErrors.RebuildRoutesFailed, $"Cannot rebuild the routes of node {nodeId}: it does not respond.");
            _log.Info($"Z-Wave: rebuilding the routes of node {nodeId}");

            // 1. The node refreshes its neighbor list.
            for (var attempt = 1; state.Stage < 1; attempt++)
            {
                var update = await RequestNodeNeighborUpdateCoreAsync(nodeId, cancellationToken).ConfigureAwait(false);
                if (update.IsSuccess) { state.Stage = 1; break; }
                if (cancellationToken.IsCancellationRequested) return Cancelled();
                _log.Debug($"Z-Wave: neighbor update of node {nodeId} failed (attempt {attempt}): {update.Error!.Message}");
                if (attempt == RebuildAttempts)
                    return Error.Conflict(ZWaveErrors.RebuildRoutesFailed,
                        $"Rebuilding the routes of node {nodeId} failed: no neighbor update after {RebuildAttempts} attempts.");
            }

            // 2. Fresh return routes to the SUC, just in case (the result does not decide the outcome).
            if (state.Stage < 2)
            {
                var suc = await AssignSucReturnRoutesCoreAsync(nodeId, cancellationToken).ConfigureAwait(false);
                if (suc.IsFailure) _log.Debug($"Z-Wave: SUC return routes for node {nodeId} not assigned: {suc.Error!.Message}");
                state.Stage = 2;
            }

            // 3. Delete all return routes, to get rid of priority return routes.
            for (var attempt = 1; state.Stage < 3; attempt++)
            {
                if (cancellationToken.IsCancellationRequested) return Cancelled();
                if ((await DeleteReturnRoutesCoreAsync(nodeId, cancellationToken).ConfigureAwait(false)).IsSuccess) { state.Stage = 3; break; }
                if (attempt == RebuildAttempts)
                    return Error.Conflict(ZWaveErrors.RebuildRoutesFailed,
                        $"Rebuilding the routes of node {nodeId} failed: return routes not deleted after {RebuildAttempts} attempts.");
            }

            // 4. Return routes to the association destinations.
            var destinations = (associatedNodeIds ?? AssociatedNodeIds(_nodes[nodeId]))
                .Where(id => id != Context.OwnNodeId && id != nodeId && id is >= 1 and <= NodeIds.MaxClassic && _nodes.ContainsKey(id))
                .Distinct().Order().ToList();
            foreach (var destination in destinations)
            {
                for (var attempt = 1; attempt <= RebuildAttempts; attempt++)
                {
                    if (cancellationToken.IsCancellationRequested) return Cancelled();
                    if ((await AssignReturnRoutesCoreAsync(nodeId, destination, cancellationToken).ConfigureAwait(false)).IsSuccess) break;
                    if (attempt == RebuildAttempts)
                        _log.Warning($"Z-Wave: no return route from node {nodeId} to node {destination} after {RebuildAttempts} attempts; continuing");
                }
            }
            _log.Info($"Z-Wave: rebuilt the routes of node {nodeId}");
            if (node is not null)
            {
                node.MoveSuspicion = null; // the routes are new, so what looked like a move is dealt with
                node.RoutesChangedByUsAt = DateTimeOffset.UtcNow;
            }
            return Result.Success();
        }
        finally
        {
            _networkLock.Release();
        }
    }

    // ── SUC, failed nodes, reset ────────────────────────────────────────────

    /// <summary>
    /// Makes a controller the SUC (static update controller) and optionally SIS (node ID server), or takes the role away.
    /// Use this controller's own node ID to configure it.
    /// </summary>
    /// <param name="nodeId">The controller that gets or loses the role.</param>
    /// <param name="enableSuc">Give (true) or take (false) the SUC role.</param>
    /// <param name="enableSis">Also the SIS role.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <remarks>Ported from zwave-js <c>configureSUC</c>.</remarks>
    public Task<Result> SetSucNodeIdAsync(ushort nodeId, bool enableSuc, bool enableSis, CancellationToken cancellationToken = default) =>
        WithNetworkLockAsync(async ct =>
        {
            var r = await Host.SendAsync(new SetSucNodeIdRequest(nodeId, Context.OwnNodeId, enableSuc, enableSis), ct).ConfigureAwait(false);
            if (r.IsFailure && r.Error!.Code is DeviceProtocolsErrors.Unreachable or DeviceProtocolsErrors.Refused)
                return Error.Conflict(ZWaveErrors.SetSucFailed, $"Node {nodeId} did not {(enableSuc ? "take" : "give up")} the SUC role.");
            if (r.IsFailure) return r.Error!;
            _log.Info($"Z-Wave: node {nodeId} {(enableSuc ? "is now" : "is no longer")} the SUC{(enableSuc && enableSis ? " and SIS" : "")}");
            return Result.Success();
        }, cancellationToken);

    /// <summary>Whether the controller has marked a node as failed (no radio traffic).</summary>
    /// <remarks>Ported from zwave-js <c>isFailedNode</c>.</remarks>
    public async Task<Result<bool>> IsFailedNodeAsync(ushort nodeId, CancellationToken cancellationToken = default)
    {
        var r = await Host.SendAsync(new IsFailedNodeRequest(nodeId), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.IsFailed;
    }

    /// <summary>
    /// Resets the controller to factory defaults. <b>This destroys the network</b>: the controller gets a new home ID and
    /// forgets every node. Afterwards the driver forgets all nodes too (raising <see cref="NodeRemoved"/> for each), and
    /// when it was started with <see cref="StartAsync"/> it reads the new home ID and node list.
    /// </summary>
    /// <remarks>
    /// Ported from zwave-js <c>hardReset</c>. zwave-js first sends Device Reset Locally to the controller's association
    /// destinations; the driver keeps no controller associations, so that step is left to the application.
    /// </remarks>
    public async Task<Result> HardResetAsync(CancellationToken cancellationToken = default)
    {
        if (!await _networkLock.WaitAsync(0, cancellationToken).ConfigureAwait(false)) return Busy();
        try
        {
            _log.Warning("Z-Wave: performing a hard reset of the controller");
            await NotifyResetAsync(cancellationToken).ConfigureAwait(false);
            var r = await Host.SendAsync(new HardResetRequest(), cancellationToken).ConfigureAwait(false);
            if (r.IsFailure)
            {
                _log.Error($"Z-Wave: hard reset failed: {r.Error!.Message}");
                return r.Error!;
            }
            ForgetAllNodes();
            UseNetworkKeys(Options.NetworkKeys, Options.LongRangeNetworkKeys); // keys of a joined network end with it
            _log.Info("Z-Wave: hard reset succeeded");
            return await RefreshIdentityAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _networkLock.Release();
        }
    }

    private void ForgetAllNodes()
    {
        foreach (var id in _nodes.Keys.ToList()) ForgetNode(id);
    }

    // After the network changed under us (hard reset, joined another network): read the new identity when we know how.
    private async Task<Result> RefreshIdentityAsync(CancellationToken ct)
    {
        if (Identity is null) return Result.Success();
        var id = await ControllerIdentity.QueryAsync(Host, ct).ConfigureAwait(false);
        if (id.IsFailure)
        {
            _log.Warning($"Z-Wave: could not read the controller identity after the network changed: {id.Error!.Message}");
            return id.Error!;
        }
        Identity = id.Value;
        Context.HomeId = id.Value!.HomeId;
        Context.OwnNodeId = id.Value.OwnNodeId;
        Context.NodeIdType = Host.Context.NodeIdType;
        if (Context.SecurityManagerS0 is { } s0) s0.OwnNodeId = id.Value.OwnNodeId;
        foreach (var n in id.Value.AllNodeIds) GetOrAddNode(n);
        return Result.Success();
    }

    // ── Replacing a failed node ─────────────────────────────────────────────

    /// <summary>
    /// Replaces a failed node with a new device under the same node ID: the controller waits for the new device to
    /// join (press its button), then it is secured as <see cref="InclusionOptions.Strategy"/> says and interviewed.
    /// </summary>
    /// <param name="nodeId">The failed node. It must not respond, and the controller must have it on its failed list.</param>
    /// <param name="options">
    /// How to secure the replacement. Its NIF is not known at this point, so the strategy is trusted:
    /// <see cref="InclusionStrategy.SecurityS2"/> and <see cref="InclusionStrategy.SecurityS0"/> bootstrap that scheme,
    /// anything else (the default here) includes the node without security. <see cref="InclusionOptions.Timeout"/> bounds
    /// each wait for the controller.
    /// </param>
    /// <param name="cancellationToken">Cancels the process.</param>
    /// <remarks>
    /// Ported from zwave-js <c>replaceFailedNode</c>. The old node is forgotten (<see cref="NodeRemoved"/>) and the new
    /// one reported through <see cref="NodeAdded"/>, as for an inclusion.
    /// </remarks>
    public async Task<Result<InclusionResult>> ReplaceFailedNodeAsync(ushort nodeId, InclusionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new InclusionOptions { Strategy = InclusionStrategy.Insecure };
        if (nodeId == Context.OwnNodeId) return Error.Validation(DeviceProtocolsErrors.Invalid, "The controller cannot replace itself.");
        if (!await _networkLock.WaitAsync(0, cancellationToken).ConfigureAwait(false)) return Busy();
        try
        {
            _log.Info($"Z-Wave: replacing failed node {nodeId}");
            if (_nodes.ContainsKey(nodeId) && await PingNodeAsync(nodeId, cancellationToken).ConfigureAwait(false))
                return Error.Conflict(DeviceProtocolsErrors.AddFailed, $"Node {nodeId} responded, so it cannot be replaced.");

            using var statuses = ListenFor<ReplaceFailedNodeStatusReport>();
            var start = await Host.ExecuteAsync(new ReplaceFailedNodeRequest(nodeId), cancellationToken).ConfigureAwait(false);
            if (start.IsFailure) return start.Error!;
            if (start.Value!.Response is ReplaceFailedNodeResponse { IsOk: false } refused)
                return Error.Conflict(DeviceProtocolsErrors.AddFailed, $"The controller did not start replacing node {nodeId}: {StartFlagsText(refused.StartFlags)}.");

            // 1. The controller is ready for the new device; 2. it has joined.
            var ready = false;
            while (true)
            {
                var report = await statuses.ReadAsync(options.Timeout, cancellationToken).ConfigureAwait(false);
                if (report is null)
                {
                    if (ready) await StopInclusionAsync(waitForCallback: false).ConfigureAwait(false);
                    return cancellationToken.IsCancellationRequested
                        ? Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Replacing the failed node was cancelled.")
                        : Error.Timeout(DeviceProtocolsErrors.AddFailed, $"Node {nodeId} was not replaced in time.");
                }
                switch (report.Status)
                {
                    case ReplaceFailedNodeStatus.NodeOk:
                        return Error.Conflict(DeviceProtocolsErrors.AddFailed, $"Node {nodeId} responded, so it cannot be replaced.");
                    case ReplaceFailedNodeStatus.FailedNodeReplaceFailed:
                        return Error.Conflict(DeviceProtocolsErrors.AddFailed, $"Node {nodeId} was not replaced.");
                    case ReplaceFailedNodeStatus.FailedNodeReplace:
                        ready = true;
                        _log.Info($"Z-Wave: node {nodeId} is ready to be replaced; waiting for the new device");
                        continue;
                    case ReplaceFailedNodeStatus.FailedNodeReplaceDone:
                        break;
                    default:
                        continue;
                }
                break;
            }
            _log.Info($"Z-Wave: failed node {nodeId} was replaced");
            return await FinishReplacementAsync(nodeId, options, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _networkLock.Release();
        }
    }

    private async Task<Result<InclusionResult>> FinishReplacementAsync(ushort nodeId, InclusionOptions options, CancellationToken ct)
    {
        ForgetNode(nodeId);
        var node = GetOrAddNode(nodeId);
        // We are talking to the device, so it is alive; a sleeping device is marked as such by its interview.
        SetStatus(node, NodeStatus.Alive);
        if (!node.IsLongRange)
        {
            var suc = await AssignSucReturnRoutesCoreAsync(nodeId, ct).ConfigureAwait(false);
            if (suc.IsFailure) _log.Debug($"Z-Wave: SUC return routes for node {nodeId} not assigned: {suc.Error!.Message}");
        }

        // Without a NIF the strategy decides; the scheme's CC is assumed supported (zwave-js does the same).
        SecurityBootstrapFailure? failure = null;
        switch (options.Strategy)
        {
            case InclusionStrategy.SecurityS2:
                node.SetCc(CommandClasses.Security2, new CcSupport(true, false, true, 1));
                failure = await SecureBootstrapS2Async(node, options, null, ct).ConfigureAwait(false);
                if (failure is null && (node.HighestSecurityClass is not { } s2 || !SecurityClasses.IsS2(s2))) failure = SecurityBootstrapFailure.Unknown;
                break;
            case InclusionStrategy.SecurityS0:
                node.SetCc(CommandClasses.Security, new CcSupport(true, false, true, 1));
                failure = await SecureBootstrapS0Async(node, isController: false, ct).ConfigureAwait(false);
                if (failure is null && node.HighestSecurityClass != SecurityClass.S0Legacy) failure = SecurityBootstrapFailure.Unknown;
                break;
            default:
                foreach (var c in SecurityClasses.Order) node.SetSecurityClass(c, false);
                break;
        }
        var result = new InclusionResult(node, failure is not null, failure);
        NodeAdded?.Invoke(result);
        if (options.Interview) _ = Task.Run(() => InterviewInBackgroundAsync(node.Id), CancellationToken.None);
        return result;
    }

    private static string StartFlagsText(ReplaceFailedNodeStartFlags flags)
    {
        var reasons = new List<string>();
        if (flags.HasFlag(ReplaceFailedNodeStartFlags.NotPrimaryController)) reasons.Add("this controller is not the primary controller");
        if (flags.HasFlag(ReplaceFailedNodeStartFlags.NodeNotFound)) reasons.Add("the node is not on the failed node list");
        if (flags.HasFlag(ReplaceFailedNodeStartFlags.ReplaceProcessBusy)) reasons.Add("the replace process is busy");
        if (flags.HasFlag(ReplaceFailedNodeStartFlags.ReplaceFailed)) reasons.Add("the controller is busy or the node responded");
        return reasons.Count == 0 ? flags.ToString() : string.Join("; ", reasons);
    }

    // ── Learn mode (joining another network) ────────────────────────────────

    /// <summary>
    /// Puts the controller into learn mode, so another network's controller can include it (as a secondary controller).
    /// The outcome arrives later through <see cref="NetworkJoined"/> or <see cref="JoiningNetworkFailed"/>; until then
    /// other network operations fail with <see cref="DeviceProtocolsErrors.Busy"/>. <see cref="StopJoiningNetworkAsync"/>
    /// leaves learn mode.
    /// </summary>
    /// <remarks>
    /// Ported from zwave-js <c>beginJoiningNetwork</c> and <c>handleLearnModeCallback</c>. Learn mode is only permitted for a
    /// primary controller that has not included nodes yet, or for a secondary controller that is not the SUC.
    /// </remarks>
    public Task<Result> BeginJoiningNetworkAsync(CancellationToken cancellationToken = default) =>
        BeginJoiningNetworkAsync(new JoinNetworkOptions(), cancellationToken);

    /// <summary>
    /// Puts the controller into learn mode, so another network's controller can include it, and takes part in the S2 or S0 key
    /// exchange the other controller starts. The outcome arrives through <see cref="JoinNetworkFinished"/>.
    /// <para>
    /// The controller forgets its present network and keys when it joins. The other controller offers security only when the
    /// node information of this one lists it: see <see cref="SetControllerNodeInformationAsync"/>, which the controller uses after
    /// its next restart.
    /// </para>
    /// </summary>
    /// <param name="options">Which security classes to ask for, and how to show the DSK.</param>
    /// <param name="cancellationToken">Cancels starting it. Use <see cref="StopJoiningNetworkAsync"/> afterwards.</param>
    public async Task<Result> BeginJoiningNetworkAsync(JoinNetworkOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.RequestedClasses.Any(SecurityClasses.Order.Contains))
            return Error.Validation(DeviceProtocolsErrors.Invalid, "At least one security class must be requested.");
        return await BeginLearnModeAsync(LearnModeIntent.Inclusion, options, ZWaveErrors.JoinNetworkFailed, "join another", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Puts the controller into learn mode, so the controller of the network it joined can exclude it. Start the exclusion there
    /// too. The outcome arrives through <see cref="NetworkLeft"/> or <see cref="LeavingNetworkFailed"/>;
    /// <see cref="StopLeavingNetworkAsync"/> stops waiting.
    /// </summary>
    /// <remarks>Ported from zwave-js <c>beginLeavingNetwork</c>. It is permitted when joining is.</remarks>
    public Task<Result> BeginLeavingNetworkAsync(CancellationToken cancellationToken = default) =>
        BeginLearnModeAsync(LearnModeIntent.NetworkWideExclusion, null, ZWaveErrors.LeaveNetworkFailed, "leave the", cancellationToken);

    private async Task<Result> BeginLearnModeAsync(LearnModeIntent mode, JoinNetworkOptions? options, string errorCode, string what, CancellationToken cancellationToken)
    {
        if (!await _networkLock.WaitAsync(0, cancellationToken).ConfigureAwait(false)) return Busy();
        if (Identity?.Capabilities is { } caps && (caps.IsSecondary ? caps.IsStaticUpdateController : !caps.NoNodesIncluded))
        {
            _networkLock.Release();
            return Error.Conflict(errorCode, "Learn mode is not permitted: this controller already manages a network.");
        }
        lock (_learnModeLock)
        {
            if (options is not null) _joinOptions = options;
            _learnMode = mode;
            _learnModeStopping = false;
        }
        MessageReceived += OnLearnModeMessage;
        Result<SetLearnModeResponse> r;
        try
        {
            r = await Host.SendAsync(new SetLearnModeRequest(mode), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            EndLearnMode(releaseLock: true);
            throw;
        }
        if (r.IsFailure)
        {
            EndLearnMode(releaseLock: true);
            return r.Error!.Code == DeviceProtocolsErrors.Refused
                ? Error.Conflict(errorCode, "The controller did not enter learn mode.")
                : r.Error!;
        }
        _log.Info($"Z-Wave: learn mode started; waiting to {what} network");
        return Result.Success();
    }

    /// <summary>Leaves learn mode started by <see cref="BeginJoiningNetworkAsync(JoinNetworkOptions, CancellationToken)"/>.</summary>
    /// <remarks>
    /// Ported from zwave-js <c>stopJoiningNetwork</c>: it sends the legacy stop, because current firmwares answer the
    /// new Stop intent negatively even though it works.
    /// </remarks>
    public Task<Result> StopJoiningNetworkAsync(CancellationToken cancellationToken = default) =>
        StopLearnModeAsync(LearnModeIntent.Inclusion, ZWaveErrors.JoinNetworkFailed, "The controller is not joining a network.", cancellationToken);

    /// <summary>Leaves learn mode started by <see cref="BeginLeavingNetworkAsync"/>; the controller stays in its network.</summary>
    /// <remarks>Ported from zwave-js <c>stopLeavingNetwork</c>.</remarks>
    public Task<Result> StopLeavingNetworkAsync(CancellationToken cancellationToken = default) =>
        StopLearnModeAsync(LearnModeIntent.NetworkWideExclusion, ZWaveErrors.LeaveNetworkFailed, "The controller is not leaving its network.", cancellationToken);

    private async Task<Result> StopLearnModeAsync(LearnModeIntent mode, string errorCode, string notRunning, CancellationToken cancellationToken)
    {
        lock (_learnModeLock)
        {
            if (_learnMode != mode) return Error.Conflict(errorCode, notRunning);
            // The legacy stop makes the firmware report "failed"; that is not a failure.
            _learnModeStopping = true;
        }
        var r = await Host.SendAsync(new SetLearnModeRequest(LearnModeIntent.LegacyStop), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure)
        {
            lock (_learnModeLock) _learnModeStopping = false;
            return r.Error!.Code == DeviceProtocolsErrors.Refused
                ? Error.Conflict(errorCode, "The controller did not leave learn mode.")
                : r.Error!;
        }
        EndLearnMode(releaseLock: true);
        _log.Info("Z-Wave: learn mode stopped");
        return Result.Success();
    }

    private void OnLearnModeMessage(ISerialApiMessage message)
    {
        if (message is not SetLearnModeCallback callback) return;
        LearnModeIntent intent;
        lock (_learnModeLock)
        {
            if (_learnMode is not { } current) return;
            if (_learnModeStopping && callback.Status == LearnModeStatus.Failed) return;
            intent = current;
        }
        switch (callback.Status)
        {
            case LearnModeStatus.Started:
                return;
            case LearnModeStatus.Failed:
                if (!EndLearnMode(releaseLock: true)) return;
                if (intent == LearnModeIntent.NetworkWideExclusion)
                {
                    _log.Warning("Z-Wave: leaving the network failed");
                    Raise(() => LeavingNetworkFailed?.Invoke(), nameof(LeavingNetworkFailed));
                    return;
                }
                _log.Warning("Z-Wave: joining the network failed");
                Raise(() => JoinNetworkFinished?.Invoke(new JoinNetworkResult(false, 0, 0, [], null)), nameof(JoinNetworkFinished));
                JoiningNetworkFailed?.Invoke();
                return;
            case LearnModeStatus.Completed:
            case LearnModeStatus.ProtocolDone when intent >= LearnModeIntent.Inclusion:
                // Keep the network lock until the new identity is read and the keys are exchanged.
                if (!EndLearnMode(releaseLock: false)) return;
                if (intent == LearnModeIntent.NetworkWideExclusion)
                {
                    _ = Task.Run(AfterLeavingNetworkAsync, CancellationToken.None);
                    return;
                }
                _log.Info($"Z-Wave: joined another network as node {callback.AssignedNodeId}");
                StartAfterJoining(callback.AssignedNodeId);
                return;
        }
    }

    private async Task AfterLeavingNetworkAsync()
    {
        try
        {
            ForgetAllNodes();
            UseNetworkKeys(Options.NetworkKeys, Options.LongRangeNetworkKeys); // the keys of that network end with it
            _ = await RefreshIdentityAsync(_cts?.Token ?? CancellationToken.None).ConfigureAwait(false); // a failure is logged there
            _log.Info("Z-Wave: left the network");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error("Z-Wave: reading the controller after it left the network failed", ex);
        }
        finally
        {
            _networkLock.Release();
        }
        Raise(() => NetworkLeft?.Invoke(), nameof(NetworkLeft));
    }

    // Leaves learn mode once; returns false when it was already left.
    private bool EndLearnMode(bool releaseLock)
    {
        lock (_learnModeLock)
        {
            if (_learnMode is null) return false;
            _learnMode = null;
        }
        MessageReceived -= OnLearnModeMessage;
        if (releaseLock) _networkLock.Release();
        return true;
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private async Task<Result> WithNetworkLockAsync(Func<CancellationToken, Task<Result>> operation, CancellationToken ct)
    {
        if (!await _networkLock.WaitAsync(0, ct).ConfigureAwait(false)) return Busy();
        try
        {
            return await operation(ct).ConfigureAwait(false);
        }
        finally
        {
            _networkLock.Release();
        }
    }

    // zwave-js node.ping(): a No Operation frame; success means the node acknowledged it.
    internal async Task<bool> PingNodeAsync(ushort nodeId, CancellationToken ct)
    {
        var r = await SendCommandAsync(new NoOperation { NodeId = nodeId },
            new SendCommandOptions { Priority = MessagePriority.Controller, SendEvenIfAsleep = true, NoReport = true, MaxSendAttempts = 1 }, ct)
            .ConfigureAwait(false);
        return r.IsSuccess;
    }

    private static bool TryBuild<T>(Func<T> create, out T? value, out Error? error) where T : class
    {
        try
        {
            value = create();
            error = null;
            return true;
        }
        catch (ArgumentException ex)
        {
            value = null;
            error = Error.Validation(DeviceProtocolsErrors.Invalid, ex.Message);
            return false;
        }
    }

    private static Error Busy() => Error.Conflict(DeviceProtocolsErrors.Busy, "Another network operation is running.");

    private static Error Cancelled() => Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The operation was cancelled.");

    private static Error LongRange(ushort nodeId) =>
        Error.Validation(DeviceProtocolsErrors.Invalid, $"Node {nodeId} uses Z-Wave Long Range, which does not route.");
}
