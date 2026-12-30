using System.Diagnostics;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Mesh;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Misc;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>The neighbour tables of the nodes were read again.</summary>
/// <param name="Nodes">How many tables were read.</param>
/// <param name="Moved">The nodes that were found to have moved by this read.</param>
public sealed record NeighborsRefreshedEventArgs(int Nodes, IReadOnlyList<ushort> Moved);

/// <summary>The outcome of <see cref="ZWaveDriver.TestLinkAsync"/>.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Sent">How many frames were sent.</param>
/// <param name="Acknowledged">How many the node acknowledged.</param>
/// <param name="MinMs">The fastest acknowledged frame in milliseconds, or null when none was.</param>
/// <param name="AvgMs">The average in milliseconds.</param>
/// <param name="MaxMs">The slowest in milliseconds.</param>
/// <param name="Route">The route the controller reported last.</param>
/// <param name="Rssi">The smoothed signal strength of the node's acknowledgements.</param>
public sealed record LinkTestResult(ushort NodeId, int Sent, int Acknowledged, int? MinMs, int? AvgMs, int? MaxMs, RouteStatistics? Route, sbyte? Rssi)
{
    /// <summary>The share of frames that were acknowledged, 0 to 1.</summary>
    public double SuccessRate => Sent == 0 ? 0 : (double)Acknowledged / Sent;
}

// Mesh knowledge: route statistics from transmit reports, neighbour tables, move detection.
public sealed partial class ZWaveDriver
{
    private static readonly TimeSpan NeighborRefreshGap = TimeSpan.FromMinutes(1);
    private DateTimeOffset _neighborsReadAt = DateTimeOffset.MinValue;
    private readonly SemaphoreSlim _neighborRefresh = new(1, 1);

    /// <summary>A node's last working route changed (not raised for signal strength alone).</summary>
    public event Action<ZWaveNode>? NodeRoutesChanged;

    /// <summary>The neighbour tables were read again.</summary>
    public event Action<NeighborsRefreshedEventArgs>? NeighborsRefreshed;

    /// <summary>A node is now thought to have moved (see <see cref="ZWaveNode.MoveSuspicion"/>).</summary>
    public event Action<ZWaveNode>? NodeMoveSuspected;

    // Records the outcome of one frame to a node (zwave-js updateRouteStatistics): a report with a route updates the routes.
    private void RecordTransmit(ZWaveNode node, TxReport? report, bool acknowledged)
    {
        if (!acknowledged)
        {
            node.UpdateStatistics(s => s with { CommandsDroppedTx = s.CommandsDroppedTx + 1 });
            return;
        }
        RouteStatistics? oldLwr = null;
        RouteStatistics? newLwr = null;
        var now = DateTimeOffset.UtcNow;
        node.UpdateStatistics(s =>
        {
            oldLwr = s.Lwr;
            var next = s with { CommandsTx = s.CommandsTx + 1, UpdatedAt = now };
            if (report is null) return next;
            sbyte? rssi = report.AckRssi is { } ack
                ? (s.Rssi is { } old && !GetBackgroundRssiResponse.IsRssiError(ack) && !GetBackgroundRssiResponse.IsRssiError(old) ? (sbyte)Math.Round(old * 0.75 + ack * 0.25) : ack)
                : s.Rssi;
            var route = new RouteStatistics(report.RepeaterNodeIds, report.RouteSpeed, report.AckRssi ?? s.Lwr?.Rssi, report.AckRepeaterRssi,
                report.FailedRouteLastFunctionalNodeId is { } a && report.FailedRouteFirstNonFunctionalNodeId is { } b && a != 0 && b != 0 ? (a, b) : null);
            newLwr = route;
            return next with
            {
                RoundTripMs = report.TxTicks > 0 ? report.TxTicks * 10 : s.RoundTripMs,
                Rssi = rssi,
                Nlwr = s.Lwr is not null && !s.Lwr.SameShape(route) ? s.Lwr : s.Nlwr,
                Lwr = route,
            };
        });
        if (newLwr is null || newLwr.SameShape(oldLwr)) return;
        InvokeSafely(() => NodeRoutesChanged?.Invoke(node), "NodeRoutesChanged");
        if (MoveCanBeJudged(node, true) && MoveDetector.FromRoutes(oldLwr, newLwr, node.Neighbors?.Contains(Context.OwnNodeId) == true) is { Count: > 0 } reasons) SuspectMove(node, reasons);
    }

    /// <summary>How long after our own neighbour update or route rebuild changes are not read as a move.</summary>
    private static readonly TimeSpan OwnChangeGrace = TimeSpan.FromHours(6);

    // A node whose neighbours or routes we changed ourselves just got new ones: that is no sign of a move. A node whose
    // neighbour table is empty had no real route before, so a "direct" route in the past tells nothing either.
    private static bool MoveCanBeJudged(ZWaveNode node, bool fromRoutes) =>
        !(node.RoutesChangedByUsAt is { } at && DateTimeOffset.UtcNow - at < OwnChangeGrace)
        && !(fromRoutes && node.Neighbors is { Count: 0 });

    private void SuspectMove(ZWaveNode node, IReadOnlyList<string> reasons)
    {
        var already = node.MoveSuspicion is not null;
        node.MoveSuspicion = new MoveSuspicion(DateTimeOffset.UtcNow, [.. node.MoveSuspicion?.Reasons ?? [], .. reasons.Where(r => node.MoveSuspicion?.Reasons.Contains(r) != true)]);
        _log.Info($"Z-Wave: node {node.Id} was probably moved: {string.Join(" ", reasons)}");
        if (!already) InvokeSafely(() => NodeMoveSuspected?.Invoke(node), "NodeMoveSuspected");
    }

    /// <summary>The network as plain facts, for <see cref="MeshAnalyzer"/> and for drawing it.</summary>
    public MeshSnapshot GetMeshSnapshot()
    {
        var own = Context.OwnNodeId;
        var nodes = _nodes.Values.OrderBy(n => n.Id).Select(n => new MeshNode(
            n.Id,
            n.Id == own ? "Controller" : (n.Link?.Entry is null ? null : n.Device!.Info.FullName) ?? $"Node {n.Id}",
            n.Id == own,
            n.Id == own || n.Protocol is { IsListening: true, IsRouting: true },
            n.IsSleeping,
            n.Status,
            n.GetValue(BatteryCc.Level()) is { } level && Cch.ToInt(level) is >= 0 and <= 100 and var pct ? pct : null,
            n.Neighbors,
            n.NeighborsUpdatedAt,
            n.Statistics,
            n.MoveSuspicion,
            n.LastSeen,
            n.GetValue(WakeUpCc.WakeUpInterval) is { } iv && Cch.ToInt(iv) is > 0 and var secs ? secs : null)).ToList();
        if (nodes.All(n => !n.IsController))
            nodes.Insert(0, new MeshNode(own, "Controller", true, true, false, NodeStatus.Alive, null, null, null, NodeStatistics.Empty, null, null, null));
        return new MeshSnapshot(DateTimeOffset.UtcNow, own, nodes);
    }

    /// <summary>Analyzes the network as it is known now (see <see cref="MeshAnalyzer"/>).</summary>
    /// <param name="options">Thresholds; null uses the defaults.</param>
    public MeshAnalysis AnalyzeMesh(MeshAnalyzerOptions? options = null) => MeshAnalyzer.Analyze(GetMeshSnapshot(), options);

    /// <summary>
    /// Sends a few No Operation frames to a node and reports how many were acknowledged, how long they took and which route
    /// and signal the controller saw. Ordinary traffic at the lowest priority; nothing on the device changes. A node that
    /// sleeps can only be tested while it is awake.
    /// </summary>
    /// <param name="nodeId">The node.</param>
    /// <param name="count">How many frames (1 to 20).</param>
    /// <param name="cancellationToken">Stops the test.</param>
    public async Task<Result<LinkTestResult>> TestLinkAsync(ushort nodeId, int count = 5, CancellationToken cancellationToken = default)
    {
        if (!_nodes.TryGetValue(nodeId, out var node) || nodeId == Context.OwnNodeId)
            return Error.NotFound(DeviceProtocolsErrors.Invalid, $"Node {nodeId} is not in the network.");
        if (node.IsSleeping && node.Status != NodeStatus.Awake)
            return Error.Conflict(DeviceProtocolsErrors.Timeout, $"Node {nodeId} sleeps. Wake it first (press its button) and run the test while it is awake.");
        count = Math.Clamp(count, 1, 20);
        var times = new List<int>();
        for (var i = 0; i < count; i++)
        {
            if (cancellationToken.IsCancellationRequested) return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The link test was cancelled.");
            var clock = Stopwatch.StartNew();
            var r = await SendCommandAsync(new NoOperation { NodeId = nodeId },
                new SendCommandOptions { NoReport = true, MaxSendAttempts = 1, Priority = MessagePriority.Poll, SendEvenIfAsleep = node.IsSleeping }, cancellationToken).ConfigureAwait(false);
            clock.Stop();
            if (r.IsSuccess) times.Add((int)clock.ElapsedMilliseconds);
            if (i < count - 1) await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken).ConfigureAwait(false);
        }
        var s = node.Statistics;
        return new LinkTestResult(nodeId, count, times.Count, times.Count > 0 ? times.Min() : null, times.Count > 0 ? (int)times.Average() : null,
            times.Count > 0 ? times.Max() : null, s.Lwr, s.Rssi);
    }

    /// <summary>Forgets that a node was thought to have moved (its routes were rebuilt, or the user says it did not move).</summary>
    /// <param name="nodeId">The node.</param>
    public void ClearMoveSuspicion(ushort nodeId)
    {
        if (_nodes.TryGetValue(nodeId, out var node)) node.MoveSuspicion = null;
    }

    private void InvokeSafely(Action action, string what)
    {
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Debug($"Z-Wave: a {what} handler threw: {ex.Message}"); }
    }

    /// <summary>
    /// Reads the neighbour table of every node from the controller. The controller answers from memory, so this sends nothing to
    /// the nodes. A node whose table changed a lot since the last read (or since the cache) is marked as probably moved.
    /// </summary>
    /// <param name="force">Read again even when the tables were read less than a minute ago.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The nodes whose tables were read, or an error when a read was refused or too soon.</returns>
    public async Task<Result<int>> RefreshNeighborsAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (!await _neighborRefresh.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return Error.Conflict(DeviceProtocolsErrors.Busy, "The neighbour tables are being read already.");
        try
        {
            if (!force && DateTimeOffset.UtcNow - _neighborsReadAt < NeighborRefreshGap)
                return Error.Conflict(DeviceProtocolsErrors.Busy, "The neighbour tables were read less than a minute ago.");
            var read = 0;
            var moved = new List<ushort>();
            foreach (var node in _nodes.Values.OrderBy(n => n.Id).ToList())
            {
                if (NodeIds.IsLongRange(node.Id)) continue;
                var r = await GetNodeNeighborsAsync(node.Id, false, cancellationToken).ConfigureAwait(false);
                if (r.IsFailure)
                {
                    _log.Debug($"Z-Wave: neighbours of node {node.Id} could not be read: {r.Error!.Message}");
                    continue;
                }
                read++;
                var previous = node.Neighbors;
                node.Neighbors = [.. r.Value!.Order()];
                node.NeighborsUpdatedAt = DateTimeOffset.UtcNow;
                if (node.Id != Context.OwnNodeId && MoveCanBeJudged(node, false) && MoveDetector.FromNeighbors(previous, node.Neighbors, Context.OwnNodeId) is { Count: > 0 } reasons)
                {
                    SuspectMove(node, reasons);
                    moved.Add(node.Id);
                }
            }
            _neighborsReadAt = DateTimeOffset.UtcNow;
            InvokeSafely(() => NeighborsRefreshed?.Invoke(new NeighborsRefreshedEventArgs(read, moved)), "NeighborsRefreshed");
            return read;
        }
        finally
        {
            _neighborRefresh.Release();
        }
    }
}
