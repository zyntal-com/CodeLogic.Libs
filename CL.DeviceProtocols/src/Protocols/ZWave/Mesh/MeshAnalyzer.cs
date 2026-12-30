using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.Mesh;

/// <summary>Thresholds of <see cref="MeshAnalyzer"/>. The defaults follow zwave-js-ui and the Z-Wave guidance on signal strength.</summary>
public sealed record MeshAnalyzerOptions
{
    /// <summary>A hop at or below this signal (dBm) is weak.</summary>
    public int WeakRssi { get; init; } = -85;

    /// <summary>A hop at or below this signal (dBm), or with no signal, is very weak.</summary>
    public int VeryWeakRssi { get; init; } = -95;

    /// <summary>A route with this many hops or more is long.</summary>
    public int LongRouteHops { get; init; } = 3;

    /// <summary>A neighbour table older than this is stale.</summary>
    public TimeSpan StaleNeighbors { get; init; } = TimeSpan.FromHours(24);

    /// <summary>A sleeping node that was not heard for this many wake-up intervals has missed its wake-ups.</summary>
    public double MissedWakeUps { get; init; } = 3;

    /// <summary>A repeater that carries at least this share of the routed nodes (and at least three) is a bottleneck.</summary>
    public double OverloadShare { get; init; } = 0.6;

    /// <summary>The share of the dropped frames, over all frames, from which a node counts as unreliable.</summary>
    public double DropShare { get; init; } = 0.2;
}

/// <summary>
/// Looks at a <see cref="MeshSnapshot"/> and says what is wrong with the mesh, why, and what would help. Pure: no I/O, no
/// clock except the snapshot's own time, so every rule can be tested with a hand-built network.
/// </summary>
public static class MeshAnalyzer
{
    private const int SignalNotAvailable = 127;
    private const int SignalSaturated = 126;
    private const int SignalNone = 125;

    /// <summary>Analyzes a snapshot.</summary>
    /// <param name="snapshot">The network.</param>
    /// <param name="options">Thresholds; null uses the defaults.</param>
    /// <returns>Findings, per-node results and the links to draw.</returns>
    public static MeshAnalysis Analyze(MeshSnapshot snapshot, MeshAnalyzerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        options ??= new MeshAnalyzerOptions();
        var byId = snapshot.Nodes.ToDictionary(n => n.Id);
        var others = snapshot.Nodes.Where(n => !n.IsController).OrderBy(n => n.Id).ToList();
        var findings = new List<MeshFinding>();
        void Add(string code, FindingSeverity sev, IEnumerable<ushort> nodes, string title, string why, SuggestedAction action) =>
            findings.Add(new MeshFinding(code, sev, [.. nodes], title, why, action));
        string Name(ushort id) => byId.TryGetValue(id, out var n) ? $"{n.Name} (node {id})" : $"node {id}";

        var reach = Reachability(snapshot, byId);
        var routed = others.Where(n => n.Statistics.Lwr is not null).ToList();

        foreach (var n in others)
        {
            var lwr = n.Statistics.Lwr;
            var nlwr = n.Statistics.Nlwr;
            var awake = n.Status != NodeStatus.Dead;

            if (n.Status == NodeStatus.Dead)
                Add("dead", FindingSeverity.Problem, [n.Id], $"{Name(n.Id)} does not answer",
                    "The controller could not reach it. Check that it has power and that its battery is not empty.", SuggestedAction.CheckPower);

            if (n.MoveSuspicion is { } moved)
                Add("moved", FindingSeverity.Warning, [n.Id], $"{Name(n.Id)} was probably moved",
                    string.Join(" ", moved.Reasons) + " Its stored routes may no longer fit where it is now.", SuggestedAction.RebuildRoutes);

            if (n.Neighbors is { Count: 0 })
                Add("isolated", FindingSeverity.Problem, [n.Id], $"{Name(n.Id)} has no neighbours",
                    "The controller knows no node that can hear it, so it has no route except by luck. " +
                    (n.IsSleeping ? "Wake it and run a neighbour update." : "Run a neighbour update."), SuggestedAction.UpdateNeighbors);
            else if (n.Neighbors is { } nb && !nb.Contains(snapshot.ControllerId))
            {
                var repeaters = nb.Where(id => byId.TryGetValue(id, out var r) && r.IsRepeater && !r.IsController).ToList();
                if (repeaters.Count == 1)
                    Add("single-repeater", FindingSeverity.Warning, [n.Id, repeaters[0]], $"{Name(n.Id)} depends on one repeater",
                        $"It has no direct link to the controller and only {Name(repeaters[0])} can repeat for it. If that node fails, {Name(n.Id)} is cut off.", SuggestedAction.AddRepeater);
                else if (repeaters.Count == 0)
                    Add("no-repeater", FindingSeverity.Problem, [n.Id], $"{Name(n.Id)} has no way to the controller",
                        "It has no direct link to the controller and none of its neighbours can repeat (battery nodes cannot). Add a mains-powered repeater near it or move it.", SuggestedAction.AddRepeater);
                else
                    Add("not-direct", FindingSeverity.Info, [n.Id], $"{Name(n.Id)} has no direct link to the controller",
                        $"It reaches the controller through {string.Join(" or ", repeaters.Select(Name))}.", SuggestedAction.None);
            }

            if (lwr is null && nlwr is not null)
                Add("backup-route", FindingSeverity.Warning, [n.Id], $"{Name(n.Id)} runs on its backup route",
                    "It has no last working route, so the controller falls back to the one before.", SuggestedAction.RebuildRoutes);
            if (lwr?.FailedBetween is { } failed)
                Add("failed-hop", FindingSeverity.Problem, [n.Id, failed.From, failed.To], $"A hop failed on the route to {Name(n.Id)}",
                    $"The last transmission failed between node {failed.From} and node {failed.To}.", SuggestedAction.RebuildRoutes);

            if (lwr is not null)
            {
                var worst = WorstHop(n, lwr, snapshot.ControllerId, options);
                if (worst is { } w)
                    Add("weak-signal", w.Level, [n.Id, w.From, w.To], $"Weak signal on the route to {Name(n.Id)}",
                        $"The hop from node {w.From} to node {w.To} measured {Describe(w.Rssi)}. " +
                        (w.Level == FindingSeverity.Problem ? "Frames are likely to be lost there." : "It works, but has little margin."),
                        w.From == snapshot.ControllerId ? SuggestedAction.MoveNode : SuggestedAction.AddRepeater);
                if (lwr.Hops >= options.LongRouteHops)
                    Add("long-route", lwr.Hops > options.LongRouteHops ? FindingSeverity.Warning : FindingSeverity.Info, [n.Id, .. lwr.Repeaters.Select(r => (ushort)r)],
                        $"The route to {Name(n.Id)} has {lwr.Hops} hops",
                        $"It goes controller → {string.Join(" → ", lwr.Repeaters)} → {n.Id}. Every hop adds delay and a chance of loss; a repeater closer to it would shorten the route.", SuggestedAction.AddRepeater);
                foreach (var r in lwr.Repeaters)
                    if (byId.TryGetValue(r, out var rn) && !rn.IsRepeater)
                        Add("bad-repeater", FindingSeverity.Problem, [n.Id, r], $"{Name(n.Id)} is routed through {Name(r)}, which cannot repeat",
                            "Battery devices that sleep do not repeat frames. Rebuild the routes so the controller learns a route that works.", SuggestedAction.RebuildRoutes);
                    else if (rn?.Status == NodeStatus.Dead)
                        Add("dead-repeater", FindingSeverity.Warning, [n.Id, r], $"{Name(n.Id)} is routed through {Name(r)}, which does not answer",
                            "Frames to it will be lost until the controller finds another route.", SuggestedAction.RebuildRoutes);
            }

            var sent = n.Statistics.CommandsTx + n.Statistics.CommandsDroppedTx;
            if (sent >= 10 && (double)n.Statistics.CommandsDroppedTx / sent >= options.DropShare)
                Add("unreliable", FindingSeverity.Warning, [n.Id], $"{Name(n.Id)} often does not acknowledge",
                    $"{n.Statistics.CommandsDroppedTx} of the last {sent} frames to it were not acknowledged.", SuggestedAction.RebuildRoutes);

            if (n.IsSleeping && awake && n.WakeUpIntervalSeconds is > 0 and var interval && n.LastSeen is { } seen
                && (snapshot.At - seen).TotalSeconds > interval * options.MissedWakeUps)
                Add("missed-wake-ups", FindingSeverity.Warning, [n.Id], $"{Name(n.Id)} has stopped waking up",
                    $"It should wake every {Format(interval)} and was last heard {Format((int)(snapshot.At - seen).TotalSeconds)} ago. " +
                    "Its notifications probably no longer reach the controller; waking it by hand and rebuilding its routes usually fixes that.", SuggestedAction.RebuildRoutes);

            if (n.Neighbors is { } table)
                foreach (var other in table.Where(o => o != snapshot.ControllerId))
                    if (byId.TryGetValue(other, out var on) && on.Neighbors is { Count: > 0 } ot && !ot.Contains(n.Id) && !on.IsController)
                        Add("one-way", FindingSeverity.Info, [n.Id, other], $"{Name(n.Id)} lists {Name(other)}, but not the other way round",
                            "A link that works in one direction only is unreliable. A neighbour update on both usually settles it.", SuggestedAction.UpdateNeighbors);
        }

        // Nodes whose loss would cut others off.
        foreach (var (id, cut) in reach.CutOffIfLost.OrderBy(kv => kv.Key))
            Add("single-point-of-failure", FindingSeverity.Warning, [id, .. cut], $"{Name(id)} is a single point of failure",
                $"If it stops, {string.Join(", ", cut.Select(Name))} can no longer reach the controller. A second repeater near them gives the mesh a spare path.", SuggestedAction.AddRepeater);

        var carried = routed.SelectMany(n => n.Statistics.Lwr!.Repeaters.Distinct()).GroupBy(r => (ushort)r).ToDictionary(g => g.Key, g => g.Count());
        if (routed.Count >= 3)
            foreach (var (id, count) in carried.Where(kv => kv.Value >= 3 && (double)kv.Value / routed.Count >= options.OverloadShare).OrderBy(kv => kv.Key))
                Add("repeater-load", FindingSeverity.Info, [id], $"{Name(id)} carries {count} of {routed.Count} routes",
                    "Most traffic goes through this one repeater. It is fine while it works, but another repeater would share the load.", SuggestedAction.AddRepeater);

        var known = others.Where(n => n.Neighbors is not null).ToList();
        if (others.Count > 0 && known.Count < others.Count)
            Add("neighbors-unknown", FindingSeverity.Info, others.Where(n => n.Neighbors is null).Select(n => n.Id), "Some neighbour tables are not read yet",
                "Without them the view cannot tell isolated nodes from unknown ones.", SuggestedAction.RefreshNeighbors);
        else if (known.Count > 0 && known.Min(n => n.NeighborsUpdatedAt ?? DateTimeOffset.MinValue) is var oldest && snapshot.At - oldest > options.StaleNeighbors)
            Add("neighbors-stale", FindingSeverity.Info, [], "The neighbour tables are old",
                $"The oldest was read {Format((int)(snapshot.At - oldest).TotalSeconds)} ago.", SuggestedAction.RefreshNeighbors);

        var ordered = findings.OrderByDescending(f => f.Severity).ThenBy(f => f.Nodes.FirstOrDefault()).ThenBy(f => f.Code, StringComparer.Ordinal).ToList();
        var nodes = others.Select(n =>
        {
            var mine = ordered.Where(f => IsAbout(f, n.Id)).ToList();
            var score = Math.Max(0, 100 - mine.Sum(f => f.Severity switch { FindingSeverity.Problem => 40, FindingSeverity.Warning => 15, _ => 3 }));
            var hops = n.Statistics.Lwr?.Hops ?? n.Statistics.Nlwr?.Hops;
            var estimated = false;
            if (hops is null && reach.Distance.TryGetValue(n.Id, out var d)) (hops, estimated) = (d, true);
            return new MeshNodeAnalysis(n.Id, hops, estimated, score, mine.Count == 0 ? null : mine.Max(f => f.Severity), [.. mine.Select(f => f.Code).Distinct()]);
        }).ToList();
        var mesh = nodes.Count == 0 ? 100 : (int)Math.Round(nodes.Average(n => n.Score));
        return new MeshAnalysis(mesh, nodes, ordered, BuildLinks(snapshot, byId));
    }

    // A finding counts against the node it is about: the first node of its list. A lost repeater's finding counts against the
    // nodes it would cut off (not the repeater), and a list of unread tables against every node on it.
    private static bool IsAbout(MeshFinding f, ushort id) => f.Code switch
    {
        "single-point-of-failure" => f.Nodes.Count > 1 && f.Nodes[0] != id && f.Nodes.Contains(id),
        "neighbors-unknown" => f.Nodes.Contains(id),
        _ => f.Nodes.Count > 0 && f.Nodes[0] == id,
    };

    // ── Reachability over the neighbour tables ──────────────────────────────

    private sealed record Reach(Dictionary<ushort, int> Distance, Dictionary<ushort, List<ushort>> CutOffIfLost);

    // Frames pass the controller and repeaters only: the graph's inner nodes are repeaters, the others are leaves.
    private static Reach Reachability(MeshSnapshot s, Dictionary<ushort, MeshNode> byId)
    {
        var edges = new Dictionary<ushort, HashSet<ushort>>();
        foreach (var n in s.Nodes)
        {
            edges.TryAdd(n.Id, []);
            foreach (var o in n.Neighbors ?? [])
            {
                if (!byId.ContainsKey(o)) continue;
                edges[n.Id].Add(o);
                edges.TryAdd(o, []);
                edges[o].Add(n.Id);
            }
        }

        Dictionary<ushort, int> Bfs(ushort? without)
        {
            var dist = new Dictionary<ushort, int> { [s.ControllerId] = 0 };
            var queue = new Queue<ushort>([s.ControllerId]);
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                if (cur != s.ControllerId && !byId[cur].IsRepeater) continue; // a leaf: reached, but passes nothing on
                foreach (var next in edges.GetValueOrDefault(cur, []))
                    if (next != without && !dist.ContainsKey(next))
                    {
                        dist[next] = dist[cur] + 1;
                        queue.Enqueue(next);
                    }
            }
            return dist;
        }

        var all = Bfs(null);
        var cut = new Dictionary<ushort, List<ushort>>();
        var tablesKnown = s.Nodes.Count(n => n.Neighbors is { Count: > 0 });
        if (tablesKnown >= 2)
            foreach (var rep in s.Nodes.Where(n => n.IsRepeater && !n.IsController && n.Status != NodeStatus.Dead))
            {
                var without = Bfs(rep.Id);
                var lost = all.Keys.Where(k => k != rep.Id && !without.ContainsKey(k)).Order().ToList();
                if (lost.Count > 0) cut[rep.Id] = lost;
            }
        return new Reach(all, cut);
    }

    // ── Signal ──────────────────────────────────────────────────────────────

    private readonly record struct Hop(ushort From, ushort To, sbyte Rssi, FindingSeverity Level);

    private static IEnumerable<(ushort From, ushort To, sbyte? Rssi)> Segments(MeshNode n, RouteStatistics route, ushort controller)
    {
        var reps = route.Repeaters;
        for (var i = 0; i <= reps.Count; i++)
            yield return (i == 0 ? controller : reps[i - 1], i < reps.Count ? reps[i] : n.Id,
                i == 0 ? route.Rssi : i - 1 < route.RepeaterRssi.Count ? route.RepeaterRssi[i - 1] : null);
    }

    private static FindingSeverity? Level(sbyte? rssi, MeshAnalyzerOptions o)
    {
        if (rssi is not { } r || r is SignalNotAvailable or SignalSaturated) return null;
        if (r == SignalNone || r <= o.VeryWeakRssi) return FindingSeverity.Problem;
        return r < 0 && r <= o.WeakRssi ? FindingSeverity.Warning : null;
    }

    private static Hop? WorstHop(MeshNode n, RouteStatistics route, ushort controller, MeshAnalyzerOptions o)
    {
        Hop? worst = null;
        foreach (var (from, to, rssi) in Segments(n, route, controller))
            if (Level(rssi, o) is { } level && (worst is null || level > worst.Value.Level || (level == worst.Value.Level && rssi < worst.Value.Rssi)))
                worst = new Hop(from, to, rssi!.Value, level);
        return worst;
    }

    private static string Describe(sbyte rssi) => rssi == SignalNone ? "no signal" : $"{rssi} dBm";

    private static string Format(int seconds) => seconds switch
    {
        < 90 => $"{seconds} s",
        < 5400 => $"{Math.Round(seconds / 60.0)} min",
        < 129600 => $"{Math.Round(seconds / 3600.0)} h",
        _ => $"{Math.Round(seconds / 86400.0)} days",
    };

    // ── Links ───────────────────────────────────────────────────────────────

    private static List<MeshLink> BuildLinks(MeshSnapshot s, Dictionary<ushort, MeshNode> byId)
    {
        var links = new Dictionary<(MeshLinkKind, ushort, ushort), MeshLink>();
        void Put(MeshLinkKind kind, ushort a, ushort b, bool oneWay, sbyte? rssi, byte? rate, ushort routeOf)
        {
            var key = (kind, (ushort)Math.Min(a, b), (ushort)Math.Max(a, b));
            links[key] = links.TryGetValue(key, out var old)
                ? old with { RoutesOf = [.. old.RoutesOf, routeOf], Rssi = old.Rssi ?? rssi, DataRate = old.DataRate ?? rate }
                : new MeshLink(kind, a, b, oneWay, rssi, rate, routeOf == 0 ? [] : [routeOf]);
        }

        foreach (var n in s.Nodes)
            foreach (var o in n.Neighbors ?? [])
            {
                if (!byId.TryGetValue(o, out var other) || o == n.Id) continue;
                var mutual = other.Neighbors?.Contains(n.Id) == true;
                var knownOther = other.Neighbors is { Count: > 0 };
                if (mutual && n.Id > o) continue; // draw a mutual pair once
                Put(MeshLinkKind.Neighbor, n.Id, o, !mutual && knownOther, null, null, 0);
            }
        foreach (var n in s.Nodes.Where(n => !n.IsController))
        {
            foreach (var (route, kind) in new[] { (n.Statistics.Lwr, MeshLinkKind.Main), (n.Statistics.Nlwr, MeshLinkKind.Backup) })
            {
                if (route is null) continue;
                foreach (var (from, to, rssi) in Segments(n, route, s.ControllerId))
                    if (byId.ContainsKey(from) && byId.ContainsKey(to))
                        Put(kind, from, to, false, rssi is SignalNotAvailable or SignalSaturated ? null : rssi, route.DataRate, n.Id);
            }
            if (n.Statistics.Lwr?.FailedBetween is { } f && byId.ContainsKey(f.From) && byId.ContainsKey(f.To))
                Put(MeshLinkKind.Failed, f.From, f.To, false, null, null, n.Id);
        }
        return [.. links.Values.OrderBy(l => l.Kind).ThenBy(l => l.From).ThenBy(l => l.To)];
    }
}
