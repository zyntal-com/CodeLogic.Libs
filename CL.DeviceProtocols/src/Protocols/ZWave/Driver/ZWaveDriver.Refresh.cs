using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>A node's refresh finished.</summary>
/// <param name="Node">The node.</param>
/// <param name="Error">Why it failed, or null when every command class was read.</param>
public sealed record NodeRefreshedEventArgs(ZWaveNode Node, Error? Error)
{
    /// <summary>Whether the node was refreshed without a failure.</summary>
    public bool Success => Error is null;
}

// Tier I: refreshing the values of nodes (state database).
public sealed partial class ZWaveDriver
{
    private readonly ConcurrentDictionary<ushort, byte> _refreshPending = new();
    private readonly ConcurrentDictionary<ushort, byte> _refreshing = new();

    /// <summary>A node's values were refreshed (or the refresh failed).</summary>
    public event Action<NodeRefreshedEventArgs>? NodeRefreshed;

    /// <summary>
    /// Reads the changing values of the nodes again: switches, meters, sensors, thermostat state, locks, battery. Nodes
    /// that can be reached are read one after the other at the lowest priority; a sleeping node is read at its next
    /// wake-up. Nodes that are not interviewed yet are left to the interview. The call returns when the nodes that
    /// could be reached are done; a failure of one node does not stop the others.
    /// </summary>
    /// <param name="nodeId">One node, or null for every node.</param>
    /// <param name="cancellationToken">Cancels the refresh.</param>
    /// <returns>Success, or the first failure of a node that was read now.</returns>
    public async Task<Result> RefreshAsync(ushort? nodeId = null, CancellationToken cancellationToken = default)
    {
        List<ZWaveNode> nodes;
        if (nodeId is { } one)
        {
            if (!_nodes.TryGetValue(one, out var node)) return Error.NotFound(DeviceProtocolsErrors.Invalid, $"Node {one} is not known.");
            if (!node.IsReady) return Error.Validation(DeviceProtocolsErrors.NotSupported, $"Node {one} is not interviewed yet.");
            nodes = [node];
        }
        else
        {
            nodes = [.. _nodes.Values.Where(n => n.Id != Context.OwnNodeId && n.IsReady).OrderBy(n => n.Id)];
        }

        Error? first = null;
        foreach (var node in nodes)
        {
            if (cancellationToken.IsCancellationRequested) return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The refresh was cancelled.");
            if (node.IsSleeping && node.Status != NodeStatus.Awake)
            {
                _refreshPending[node.Id] = 0;
                _log.Debug($"Z-Wave: node {node.Id} sleeps; its values are refreshed at the next wake-up");
                continue;
            }
            var r = await RefreshNodeAsync(node, cancellationToken).ConfigureAwait(false);
            if (r.IsFailure) first ??= r.Error;
        }
        return first is null ? Result.Success() : first;
    }

    /// <summary>Whether a node waits for its next wake-up to be refreshed.</summary>
    /// <param name="nodeId">The node.</param>
    public bool IsRefreshPending(ushort nodeId) => _refreshPending.ContainsKey(nodeId);

    private async Task<Result> RefreshNodeAsync(ZWaveNode node, CancellationToken ct, Func<CommandClasses, byte, bool>? only = null)
    {
        if (!_refreshing.TryAdd(node.Id, 0)) return Result.Success(); // already running
        node.KeepAwake = true;
        try
        {
            var r = await new NodeRefresh(this).RefreshAsync(node, ct, only).ConfigureAwait(false);
            _log.Debug($"Z-Wave: node {node.Id} refreshed{(r.IsFailure ? $" with a failure: {r.Error!.Message}" : "")}");
            try
            {
                NodeRefreshed?.Invoke(new NodeRefreshedEventArgs(node, r.IsFailure ? r.Error : null));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log.Debug($"Z-Wave: a NodeRefreshed handler threw: {ex.Message}");
            }
            return r;
        }
        finally
        {
            _refreshing.TryRemove(node.Id, out _);
            node.KeepAwake = false;
            ReleaseKeepAwake(node);
        }
    }

    // Called when a node wakes up: refresh it if that was waiting for the wake-up.
    private void RefreshAfterWakeUp(ZWaveNode node)
    {
        var token = _cts?.Token ?? CancellationToken.None;
        if (_refreshPending.TryRemove(node.Id, out _)) _ = Task.Run(() => RefreshNodeAsync(node, token), CancellationToken.None);
        else if (Options.RefreshStaleValues) _ = Task.Run(() => RefreshStaleValuesAsync(node, token), CancellationToken.None);
    }
}
