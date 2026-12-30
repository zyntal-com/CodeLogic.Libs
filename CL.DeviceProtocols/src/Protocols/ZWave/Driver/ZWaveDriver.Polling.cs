using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

// Tier I: opt-in polling of values that a device does not report by itself (ZWavePart.Polls).
public sealed partial class ZWaveDriver
{
    private readonly Dictionary<(ushort Node, ValueId Value), DateTimeOffset> _lastPolled = [];

    /// <summary>
    /// Reads the values that devices ask to poll (<see cref="ZWavePart.Polls"/>) and that are due, at the lowest priority. A value is due when
    /// neither a report nor an earlier poll touched it within its interval; devices that report are never polled.
    /// Nodes that sleep or are dead are left alone.
    /// </summary>
    /// <param name="now">The current time.</param>
    /// <param name="maxPolls">The most values to read in this pass (the radio budget).</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <returns>The number of values that were read.</returns>
    public async Task<int> PollDueAsync(DateTimeOffset now, int maxPolls, CancellationToken cancellationToken = default)
    {
        var done = 0;
        foreach (var node in _nodes.Values.OrderBy(n => n.Id))
        {
            if (done >= maxPolls) break;
            if (!node.IsReady || node.IsSleeping || node.Status == NodeStatus.Dead || node.Part?.Polls is not { Count: > 0 } polls) continue;
            foreach (var poll in polls)
            {
                if (done >= maxPolls || cancellationToken.IsCancellationRequested) return done;
                var interval = TimeSpan.FromSeconds(Math.Max(poll.Seconds, DevicePoll.MinSeconds));
                var updated = node.GetState(poll.Value) is { } s && s.UpdatedAt != DateTimeOffset.MinValue ? s.UpdatedAt : DateTimeOffset.MinValue;
                var polled = _lastPolled.TryGetValue((node.Id, poll.Value), out var p) ? p : DateTimeOffset.MinValue;
                if (now - (updated > polled ? updated : polled) < interval) continue;
                _lastPolled[(node.Id, poll.Value)] = now;
                done++;
                var r = await PollValueAsync(node.Id, poll.Value, cancellationToken).ConfigureAwait(false);
                if (r.IsFailure) _log.Debug($"Z-Wave: poll of node {node.Id} {poll.Value} failed: {r.Error!.Message}");
            }
        }
        return done;
    }

    /// <summary>Runs <see cref="PollDueAsync"/> about every ten seconds until cancelled.</summary>
    /// <param name="pollsPerMinute">The most values to read per minute.</param>
    /// <param name="cancellationToken">Stops the loop.</param>
    public async Task RunPollingAsync(int pollsPerMinute, CancellationToken cancellationToken)
    {
        var perPass = Math.Max(1, pollsPerMinute / 6);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
                await PollDueAsync(DateTimeOffset.UtcNow, perPass, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }
}
