using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

// Tier I: health pings for nodes that have been quiet, with back-off for dead nodes.
public sealed partial class ZWaveDriver
{
    private readonly Dictionary<ushort, (DateTimeOffset Last, int Failures)> _pings = [];

    /// <summary>
    /// Sends a No Operation to every node that can be reached and was not heard from within <paramref name="quiet"/>, at
    /// the lowest priority. An answer makes the node alive; no answer marks it dead (its values become unconfirmed).
    /// A dead node is pinged again after 1, 2, 4 … minutes, at most every <paramref name="quiet"/>; when it answers it is
    /// refreshed. Nodes that sleep are not pinged.
    /// </summary>
    /// <param name="now">The current time.</param>
    /// <param name="quiet">How long a node may be silent before it is pinged.</param>
    /// <param name="maxPings">The most pings in this pass.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <returns>The number of pings sent.</returns>
    public async Task<int> CheckHealthAsync(DateTimeOffset now, TimeSpan quiet, int maxPings, CancellationToken cancellationToken = default)
    {
        var sent = 0;
        foreach (var node in _nodes.Values.OrderBy(n => n.Id))
        {
            if (sent >= maxPings || cancellationToken.IsCancellationRequested) break;
            if (node.Id == Context.OwnNodeId || !node.IsReady || node.IsSleeping) continue;
            var pinged = _pings.TryGetValue(node.Id, out var p) ? p : (Last: DateTimeOffset.MinValue, Failures: 0);
            if (node.Status == NodeStatus.Dead)
            {
                var backoff = TimeSpan.FromMinutes(Math.Min(Math.Pow(2, Math.Min(pinged.Failures, 10)), quiet.TotalMinutes));
                if (now - pinged.Last < backoff) continue;
            }
            else
            {
                var heard = node.LastSeen is { } seen && seen > pinged.Last ? seen : pinged.Last;
                if (now - heard < quiet) continue;
            }
            sent++;
            var r = await SendCommandAsync(new NoOperation { NodeId = node.Id },
                new SendCommandOptions { MaxSendAttempts = 1, Priority = MessagePriority.Poll, NoReport = true }, cancellationToken).ConfigureAwait(false);
            _pings[node.Id] = (now, r.IsSuccess ? 0 : pinged.Failures + 1);
            if (r.IsFailure) _log.Debug($"Z-Wave: node {node.Id} did not answer a ping: {r.Error!.Message}");
        }
        return sent;
    }

    /// <summary>Runs <see cref="CheckHealthAsync"/> every half minute until cancelled.</summary>
    /// <param name="quiet">How long a node may be silent before it is pinged.</param>
    /// <param name="cancellationToken">Stops the loop.</param>
    public async Task RunHealthChecksAsync(TimeSpan quiet, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
                await CheckHealthAsync(DateTimeOffset.UtcNow, quiet, 2, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }
}
