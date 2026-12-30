using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Mesh;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>What to heal and how. Healing writes: it makes the controller and the nodes learn their neighbours and routes again.</summary>
public sealed record HealOptions
{
    /// <summary>The nodes to heal; null means every node except the controller.</summary>
    public IReadOnlyList<ushort>? Nodes { get; init; }

    /// <summary>Heal only the nodes the mesh analysis suggests a neighbour update or a route rebuild for.</summary>
    public bool OnlyFlagged { get; init; }

    /// <summary>Also heal battery nodes that sleep: each is healed when it wakes up. Without this they are skipped.</summary>
    public bool IncludeSleeping { get; init; } = true;

    /// <summary>How long to wait for a sleeping node to wake up before giving up on it in this run.</summary>
    public TimeSpan SleepingWait { get; init; } = TimeSpan.FromHours(1);

    /// <summary>
    /// How many wake-ups a sleeping node gets. Some battery devices go back to sleep after a few seconds, before a whole
    /// rebuild is done; the work then continues where it stopped at the next wake-up.
    /// </summary>
    public int WakeUpRounds { get; init; } = 4;

    /// <summary>Skip nodes that are marked dead (they cannot take part).</summary>
    public bool SkipDead { get; init; } = true;
}

/// <summary>How a node's heal ended.</summary>
public enum HealNodeStatus
{
    /// <summary>The node's routes were rebuilt.</summary>
    Succeeded,
    /// <summary>The rebuild failed.</summary>
    Failed,
    /// <summary>The neighbour update worked but the rest did not finish (the node fell asleep and did not wake up again in this run).</summary>
    Partial,
    /// <summary>The node was left out (dead, sleeping with sleepers excluded, or not flagged).</summary>
    Skipped,
    /// <summary>A sleeping node did not wake up in time.</summary>
    NotAwake,
    /// <summary>The run was cancelled before the node.</summary>
    Cancelled,
}

/// <summary>The outcome for one node.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Status">How it ended.</param>
/// <param name="Message">Why, for anything but success.</param>
public sealed record HealNodeResult(ushort NodeId, HealNodeStatus Status, string? Message);

/// <summary>The outcome of a heal run.</summary>
/// <param name="Nodes">One entry per node considered.</param>
/// <param name="Cancelled">Whether the run was cancelled.</param>
public sealed record HealResult(IReadOnlyList<HealNodeResult> Nodes, bool Cancelled)
{
    /// <summary>How many nodes were healed.</summary>
    public int Succeeded => Nodes.Count(n => n.Status == HealNodeStatus.Succeeded);

    /// <summary>How many nodes failed or did not wake up.</summary>
    public int Failed => Nodes.Count(n => n.Status is HealNodeStatus.Failed or HealNodeStatus.NotAwake);

    /// <summary>How many nodes were only partly healed.</summary>
    public int Partial => Nodes.Count(n => n.Status == HealNodeStatus.Partial);
}

/// <summary>Progress of a heal run.</summary>
/// <param name="Done">Nodes finished (healed, failed or skipped).</param>
/// <param name="Total">Nodes in the run.</param>
/// <param name="NodeId">The node that just changed, or null at the start and the end.</param>
/// <param name="Status">How that node ended, or null when it is only starting or waiting.</param>
/// <param name="Message">What is happening, in words.</param>
/// <param name="Waiting">The battery nodes that are still waiting for their wake-up.</param>
public sealed record HealProgress(int Done, int Total, ushort? NodeId, HealNodeStatus? Status, string Message, IReadOnlyList<ushort>? Waiting = null);

// Heal: rebuild the routes of the network, node by node.
public sealed partial class ZWaveDriver
{
    private int _healing;

    /// <summary>A heal run made progress.</summary>
    public event Action<HealProgress>? HealProgressed;

    /// <summary>Whether a heal run is in progress.</summary>
    public bool IsHealing => Volatile.Read(ref _healing) != 0;

    /// <summary>
    /// Rebuilds the routes of the network: for each node a neighbour update and new return routes
    /// (<see cref="RebuildNodeRoutesAsync"/>). Nodes that can be reached are done one after the other, closest to the controller
    /// first, so repeaters learn their neighbours before the nodes behind them. Battery nodes are done when they wake up
    /// (each waits on its own, so a node that sleeps never holds up the others). One run at a time. This <b>writes</b> to the
    /// controller and the nodes; the caller decides when. There is no timer here: an application schedules it.
    /// </summary>
    /// <param name="options">What to heal; null heals every node.</param>
    /// <param name="progress">Told about every step (the <see cref="HealProgressed"/> event is raised too).</param>
    /// <param name="cancellationToken">Stops the run; nodes not yet done are reported as cancelled.</param>
    /// <returns>The outcome per node, or an error when a run is in progress already.</returns>
    public async Task<Result<HealResult>> HealNetworkAsync(HealOptions? options = null, IProgress<HealProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        options ??= new HealOptions();
        if (Interlocked.CompareExchange(ref _healing, 1, 0) != 0)
            return Error.Conflict(DeviceProtocolsErrors.Busy, "A heal run is in progress already.");
        try
        {
            var analysis = AnalyzeMesh();
            var hops = analysis.Nodes.ToDictionary(n => n.Id, n => n.Hops ?? int.MaxValue);
            var flagged = analysis.Findings.Where(f => f.Action is SuggestedAction.RebuildRoutes or SuggestedAction.UpdateNeighbors && f.Severity >= FindingSeverity.Warning)
                .Select(f => f.Nodes.FirstOrDefault()).ToHashSet();
            var candidates = (options.Nodes ?? [.. _nodes.Keys]).Where(id => id != Context.OwnNodeId && _nodes.ContainsKey(id)).Distinct()
                .OrderBy(id => hops.GetValueOrDefault(id, int.MaxValue)).ThenBy(id => id).ToList();

            var results = new Dictionary<ushort, HealNodeResult>();
            var done = 0;
            var total = candidates.Count;
            var gate = new SemaphoreSlim(1, 1);
            var waiting = new SortedSet<ushort>();
            void Report(ushort? id, HealNodeStatus? status, string message)
            {
                ushort[] waits;
                lock (waiting) waits = [.. waiting];
                var p = new HealProgress(done, total, id, status, message, waits);
                progress?.Report(p);
                InvokeSafely(() => HealProgressed?.Invoke(p), "HealProgressed");
            }
            void Finish(ushort id, HealNodeStatus status, string? message)
            {
                lock (waiting) waiting.Remove(id);
                lock (results)
                {
                    results[id] = new HealNodeResult(id, status, message);
                    done++;
                }
                Report(id, status, message ?? status.ToString());
            }

            Report(null, null, $"Healing {total} node(s)");
            var awakeNow = new List<ZWaveNode>();
            var sleepers = new List<ZWaveNode>();
            foreach (var id in candidates)
            {
                var node = _nodes[id];
                if (options.SkipDead && node.Status == NodeStatus.Dead) Finish(id, HealNodeStatus.Skipped, "The node does not answer.");
                else if (options.OnlyFlagged && !flagged.Contains(id)) Finish(id, HealNodeStatus.Skipped, "Nothing in the analysis suggests a rebuild.");
                else if (node.IsSleeping && node.Status != NodeStatus.Awake)
                {
                    if (options.IncludeSleeping) sleepers.Add(node);
                    else Finish(id, HealNodeStatus.Skipped, "The node sleeps.");
                }
                else awakeNow.Add(node);
            }

            async Task HealOneAsync(ZWaveNode node)
            {
                Report(node.Id, null, $"Rebuilding the routes of node {node.Id}");
                node.KeepAwake = true;
                try
                {
                    var r = await RebuildNodeRoutesAsync(node.Id, null, cancellationToken).ConfigureAwait(false);
                    if (r.IsSuccess) Finish(node.Id, HealNodeStatus.Succeeded, null);
                    else if (r.Error!.Code == DeviceProtocolsErrors.Cancelled) Finish(node.Id, HealNodeStatus.Cancelled, "Cancelled.");
                    else Finish(node.Id, HealNodeStatus.Failed, r.Error.Message);
                }
                finally
                {
                    node.KeepAwake = false;
                    if (node.IsSleeping) ReleaseKeepAwake(node);
                }
            }

            // Sleeping nodes: each waits for its own wake-up, takes its turn at the lock, and carries on at the next
            // wake-up when it falls asleep before the rebuild is done.
            var sleeperTasks = sleepers.Select(async node =>
            {
                var state = new RebuildState();
                string? last = null;
                for (var round = 1; round <= Math.Max(1, options.WakeUpRounds); round++)
                {
                    // A node that stopped answering in the last round is asleep again: wait for a new wake-up, not the old one.
                    if (round > 1 && node.Status == NodeStatus.Awake) node.Status = NodeStatus.Asleep;
                    lock (waiting) waiting.Add(node.Id);
                    Report(node.Id, null, round == 1 ? $"Waiting for node {node.Id} to wake up" : $"Waiting for node {node.Id} to wake up again ({(state.Stage > 0 ? "neighbours updated" : "not started")})");
                    var awake = await WaitForWakeUpAsync(node, cancellationToken, options.SleepingWait).ConfigureAwait(false);
                    lock (waiting) waiting.Remove(node.Id);
                    if (awake.IsFailure)
                    {
                        if (cancellationToken.IsCancellationRequested) Finish(node.Id, HealNodeStatus.Cancelled, "Cancelled.");
                        else if (state.Stage > 0) Finish(node.Id, HealNodeStatus.Partial, $"The neighbour list was updated, the rest was not done: {awake.Error!.Message}");
                        else Finish(node.Id, HealNodeStatus.NotAwake, awake.Error!.Message);
                        return;
                    }
                    node.KeepAwake = true;
                    try
                    {
                        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                        try
                        {
                            Report(node.Id, null, $"Rebuilding the routes of node {node.Id}");
                            var r = await RebuildNodeRoutesResumableAsync(node.Id, null, state, cancellationToken).ConfigureAwait(false);
                            if (r.IsSuccess) { Finish(node.Id, HealNodeStatus.Succeeded, null); return; }
                            last = r.Error!.Message;
                            if (r.Error.Code == DeviceProtocolsErrors.Cancelled) { Finish(node.Id, HealNodeStatus.Cancelled, "Cancelled."); return; }
                        }
                        finally
                        {
                            gate.Release();
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        Finish(node.Id, HealNodeStatus.Cancelled, "Cancelled.");
                        return;
                    }
                    finally
                    {
                        node.KeepAwake = false;
                        ReleaseKeepAwake(node);
                    }
                }
                Finish(node.Id, state.Stage > 0 ? HealNodeStatus.Partial : HealNodeStatus.Failed,
                    state.Stage > 0 ? $"The neighbour list was updated; the rest did not finish in {options.WakeUpRounds} wake-ups. {last}" : last);
            }).ToList();

            // Nodes that are reachable now: one after the other, closest to the controller first.
            foreach (var node in awakeNow)
            {
                if (cancellationToken.IsCancellationRequested) { Finish(node.Id, HealNodeStatus.Cancelled, "Cancelled."); continue; }
                try
                {
                    await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try { await HealOneAsync(node).ConfigureAwait(false); }
                    finally { gate.Release(); }
                }
                catch (OperationCanceledException)
                {
                    Finish(node.Id, HealNodeStatus.Cancelled, "Cancelled.");
                }
            }
            await Task.WhenAll(sleeperTasks).ConfigureAwait(false);

            var cancelled = cancellationToken.IsCancellationRequested;
            await RefreshNeighborsAsync(force: true, CancellationToken.None).ConfigureAwait(false); // read what the rebuild learned
            Report(null, null, cancelled ? "Cancelled" : "Done");
            return new HealResult([.. results.Values.OrderBy(r => r.NodeId)], cancelled);
        }
        finally
        {
            Volatile.Write(ref _healing, 0);
        }
    }
}
