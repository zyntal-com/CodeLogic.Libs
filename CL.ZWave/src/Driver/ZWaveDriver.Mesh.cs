using CL.ZWave.Core;
using CL.ZWave.Mesh;
using CL.ZWave.Nodes;
using CL.ZWave.Serial.Api.Misc;
using CodeLogic.Core.Results;

namespace CL.ZWave.Driver;

/// <summary>The neighbour tables of the nodes were read again.</summary>
/// <param name="Nodes">How many tables were read.</param>
/// <param name="Moved">The nodes that were found to have moved by this read.</param>
public sealed record NeighborsRefreshedEventArgs(int Nodes, IReadOnlyList<ushort> Moved);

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
        if (MoveDetector.FromRoutes(oldLwr, newLwr) is { Count: > 0 } reasons) SuspectMove(node, reasons);
    }

    private void SuspectMove(ZWaveNode node, IReadOnlyList<string> reasons)
    {
        var already = node.MoveSuspicion is not null;
        node.MoveSuspicion = new MoveSuspicion(DateTimeOffset.UtcNow, [.. node.MoveSuspicion?.Reasons ?? [], .. reasons.Where(r => node.MoveSuspicion?.Reasons.Contains(r) != true)]);
        _log.Info($"Z-Wave: node {node.Id} was probably moved: {string.Join(" ", reasons)}");
        if (!already) InvokeSafely(() => NodeMoveSuspected?.Invoke(node), "NodeMoveSuspected");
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
            return Error.Conflict(ZWaveErrors.NetworkBusy, "The neighbour tables are being read already.");
        try
        {
            if (!force && DateTimeOffset.UtcNow - _neighborsReadAt < NeighborRefreshGap)
                return Error.Conflict(ZWaveErrors.NetworkBusy, "The neighbour tables were read less than a minute ago.");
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
                if (node.Id != Context.OwnNodeId && MoveDetector.FromNeighbors(previous, node.Neighbors, Context.OwnNodeId) is { Count: > 0 } reasons)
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
