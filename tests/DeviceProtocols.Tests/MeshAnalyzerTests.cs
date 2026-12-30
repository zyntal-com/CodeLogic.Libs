using CL.DeviceProtocols.Protocols.ZWave.Mesh;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace DeviceProtocols.Tests;

/// <summary>The mesh analyzer on hand-built networks; the IDs and numbers are made up.</summary>
public class MeshAnalyzerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static MeshNode Controller() => new(1, "Controller", true, true, false, NodeStatus.Alive, null, [], Now, NodeStatistics.Empty, null, null, null);

    private static MeshNode Mains(ushort id, ushort[]? neighbors, NodeStatistics? stats = null, NodeStatus status = NodeStatus.Alive, MoveSuspicion? moved = null) =>
        new(id, $"Plug {id}", false, true, false, status, null, neighbors, Now, stats ?? NodeStatistics.Empty, moved, Now, null);

    private static MeshNode Battery(ushort id, ushort[]? neighbors, NodeStatistics? stats = null, DateTimeOffset? lastSeen = null, int? interval = 300) =>
        new(id, $"Thermostat {id}", false, false, true, NodeStatus.Asleep, 80, neighbors, Now, stats ?? NodeStatistics.Empty, null, lastSeen ?? Now, interval);

    private static NodeStatistics Route(RouteStatistics lwr, RouteStatistics? nlwr = null) =>
        new(5, 0, 5, 30, lwr.Rssi, lwr, nlwr, Now);

    private static RouteStatistics Hop(sbyte? rssi, params byte[] repeaters) => new(repeaters, 2, rssi, []);

    private static MeshAnalysis Analyze(params MeshNode[] nodes) => MeshAnalyzer.Analyze(new MeshSnapshot(Now, 1, [Controller(), .. nodes]));

    private static MeshFinding? Find(MeshAnalysis a, string code, ushort? node = null) =>
        a.Findings.FirstOrDefault(f => f.Code == code && (node is null || f.Nodes.Contains(node.Value)));

    // ── The LC-13 situation: one thermostat direct, one behind a plug, one with no neighbours at all ─────────────

    [Fact]
    public void A_node_with_no_neighbours_is_isolated_and_a_node_without_a_direct_link_depends_on_its_repeater()
    {
        var a = Analyze(
            Battery(6, [1, 11]),
            Mains(11, [1, 6, 13]),
            Battery(9, []),
            Battery(13, [5, 11]),
            Battery(5, [1, 4, 13]));

        var isolated = Find(a, "isolated", 9)!;
        Assert.Equal(FindingSeverity.Problem, isolated.Severity);
        Assert.Equal(SuggestedAction.UpdateNeighbors, isolated.Action);
        Assert.Contains("Wake it", isolated.Why, StringComparison.Ordinal);

        var single = Find(a, "single-repeater", 13)!; // node 5 is a battery node and cannot repeat
        Assert.Equal([(ushort)13, (ushort)11], single.Nodes);
        Assert.Null(Find(a, "isolated", 6));
        Assert.Null(Find(a, "not-direct", 6));
        Assert.True(a.Nodes.Single(n => n.Id == 9).Score < a.Nodes.Single(n => n.Id == 6).Score);
        Assert.Equal(100, a.Nodes.Single(n => n.Id == 6).Score);
    }

    [Fact]
    public void A_node_without_a_direct_link_and_without_any_repeater_has_no_way_to_the_controller()
    {
        var a = Analyze(Battery(13, [5]), Battery(5, [13]));
        Assert.Equal(FindingSeverity.Problem, Find(a, "no-repeater", 13)!.Severity);
    }

    [Fact]
    public void Two_repeaters_in_reach_are_only_a_hint()
    {
        var a = Analyze(Mains(11, [1, 6]), Mains(12, [1, 6]), Battery(6, [11, 12]));
        var f = Find(a, "not-direct", 6)!;
        Assert.Equal(FindingSeverity.Info, f.Severity);
        Assert.Null(Find(a, "single-point-of-failure"));
    }

    [Fact]
    public void A_repeater_whose_loss_cuts_nodes_off_is_a_single_point_of_failure_and_the_penalty_falls_on_the_cut_off_nodes()
    {
        var a = Analyze(Mains(11, [1, 6, 7]), Battery(6, [11]), Battery(7, [11]));
        var f = Find(a, "single-point-of-failure", 11)!;
        Assert.Equal<ushort>([11, 6, 7], f.Nodes);
        Assert.Equal(100, a.Nodes.Single(n => n.Id == 11).Score);
        Assert.True(a.Nodes.Single(n => n.Id == 6).Score < 100);
    }

    // ── Signal ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(-70, null)]
    [InlineData(-84, null)]
    [InlineData(-85, FindingSeverity.Warning)]
    [InlineData(-94, FindingSeverity.Warning)]
    [InlineData(-95, FindingSeverity.Problem)]
    [InlineData(125, FindingSeverity.Problem)]  // no signal detected
    [InlineData(126, null)]                     // receiver saturated: not a weak signal
    [InlineData(127, null)]                     // not measured
    public void Signal_strength_is_graded_by_the_thresholds(int rssi, FindingSeverity? expected)
    {
        var a = Analyze(Mains(5, [1], Route(Hop((sbyte)rssi))));
        Assert.Equal(expected, Find(a, "weak-signal", 5)?.Severity);
    }

    [Fact]
    public void The_weakest_hop_is_named_and_a_weak_first_hop_suggests_moving_the_node()
    {
        var route = new RouteStatistics([11], 2, -60, [-90]); // controller->11 -60 dBm; 11->node -90
        var a = Analyze(Mains(11, [1, 5]), Mains(5, [11], Route(route)));
        var f = Find(a, "weak-signal", 5)!;
        Assert.Equal<ushort>([5, 11, 5], f.Nodes);
        Assert.Equal(SuggestedAction.AddRepeater, f.Action);
        Assert.Contains("-90 dBm", f.Why, StringComparison.Ordinal);

        var direct = Analyze(Mains(5, [1], Route(Hop(-93))));
        Assert.Equal(SuggestedAction.MoveNode, Find(direct, "weak-signal", 5)!.Action);
    }

    // ── Routes ──────────────────────────────────────────────────────────────

    [Fact]
    public void Long_routes_failed_hops_and_backup_routes_are_reported()
    {
        var long3 = Analyze(Mains(11, [1, 12]), Mains(12, [11, 13]), Mains(13, [12, 5]), Mains(5, [13], Route(Hop(-70, 11, 12, 13))));
        Assert.Equal(FindingSeverity.Warning, Find(long3, "long-route", 5)!.Severity); // 4 hops

        var two = Analyze(Mains(11, [1, 5]), Mains(5, [11], Route(Hop(-70, 11))));
        Assert.Null(Find(two, "long-route"));

        var failed = Analyze(Mains(11, [1, 5]), Mains(5, [11], Route(new RouteStatistics([11], 2, -70, [], (11, 5)))));
        Assert.Equal(FindingSeverity.Problem, Find(failed, "failed-hop", 5)!.Severity);

        var backup = Analyze(Mains(5, [1], new NodeStatistics(1, 0, 1, 30, -70, null, Hop(-70), Now)));
        Assert.Equal(SuggestedAction.RebuildRoutes, Find(backup, "backup-route", 5)!.Action);
    }

    [Fact]
    public void A_route_through_a_battery_node_or_a_dead_node_is_reported()
    {
        var a = Analyze(Battery(6, [1, 5]), Mains(5, [6], Route(Hop(-70, 6))));
        Assert.Equal(FindingSeverity.Problem, Find(a, "bad-repeater", 5)!.Severity);

        var dead = Analyze(Mains(11, [1, 5], status: NodeStatus.Dead), Mains(5, [11], Route(Hop(-70, 11))));
        Assert.NotNull(Find(dead, "dead-repeater", 5));
        Assert.NotNull(Find(dead, "dead", 11));
    }

    [Fact]
    public void A_repeater_that_carries_most_of_the_routes_is_noted()
    {
        var a = Analyze(Mains(11, [1, 5, 6, 7]), Mains(5, [11], Route(Hop(-70, 11))), Mains(6, [11], Route(Hop(-70, 11))), Mains(7, [11], Route(Hop(-70, 11))));
        Assert.Equal(FindingSeverity.Info, Find(a, "repeater-load", 11)!.Severity);
    }

    // ── Behaviour ───────────────────────────────────────────────────────────

    [Fact]
    public void A_battery_node_that_stopped_waking_up_is_reported_with_the_missed_time()
    {
        var quiet = Analyze(Battery(9, [1], lastSeen: Now.AddMinutes(-40)));  // 300 s interval, 40 min silent
        var f = Find(quiet, "missed-wake-ups", 9)!;
        Assert.Contains("every 5 min", f.Why, StringComparison.Ordinal);

        Assert.Null(Find(Analyze(Battery(9, [1], lastSeen: Now.AddMinutes(-10))), "missed-wake-ups"));       // within 3 intervals? 10 min > 3 x 5 min
        Assert.Null(Find(Analyze(Battery(9, [1], lastSeen: Now.AddMinutes(-40), interval: null)), "missed-wake-ups")); // interval unknown
    }

    [Fact]
    public void A_moved_node_and_an_unreliable_node_come_with_a_rebuild_suggestion()
    {
        var moved = Analyze(Mains(5, [1], moved: new MoveSuspicion(Now, ["Its neighbours changed a lot."])));
        var f = Find(moved, "moved", 5)!;
        Assert.Equal(SuggestedAction.RebuildRoutes, f.Action);
        Assert.Contains("neighbours changed", f.Why, StringComparison.Ordinal);

        var flaky = Analyze(Mains(5, [1], new NodeStatistics(7, 5, 3, 30, -70, Hop(-70), null, Now)));
        Assert.NotNull(Find(flaky, "unreliable", 5));
        Assert.Null(Find(Analyze(Mains(5, [1], new NodeStatistics(7, 1, 3, 30, -70, Hop(-70), null, Now))), "unreliable")); // too few frames
    }

    [Fact]
    public void A_link_listed_in_one_direction_only_is_noted()
    {
        var a = Analyze(Mains(5, [1, 6]), Mains(6, [1]));
        Assert.NotNull(Find(a, "one-way", 5));
        Assert.Contains(a.Links, l => l.Kind == MeshLinkKind.Neighbor && l.From == 5 && l.To == 6 && l.OneWay);
    }

    [Fact]
    public void Neighbour_tables_that_are_missing_or_old_are_noted()
    {
        var missing = Analyze(Mains(5, null), Mains(6, [1]));
        Assert.Equal([(ushort)5], Find(missing, "neighbors-unknown")!.Nodes);
        Assert.Null(Find(missing, "isolated", 5)); // unknown is not isolated

        var old = Analyze(Mains(5, [1]) with { NeighborsUpdatedAt = Now.AddDays(-3) });
        Assert.Equal(SuggestedAction.RefreshNeighbors, Find(old, "neighbors-stale")!.Action);
    }

    // ── Hops, score, links ──────────────────────────────────────────────────

    [Fact]
    public void Hops_come_from_the_route_or_are_estimated_from_the_neighbour_tables()
    {
        var a = Analyze(Mains(11, [1, 5, 6]), Mains(5, [11], Route(Hop(-70, 11))), Mains(6, [11]));
        var five = a.Nodes.Single(n => n.Id == 5);
        Assert.Equal((2, false), (five.Hops, five.HopsEstimated));
        var six = a.Nodes.Single(n => n.Id == 6);
        Assert.Equal((2, true), (six.Hops, six.HopsEstimated));
        Assert.Equal(1, a.Nodes.Single(n => n.Id == 11).Hops);
    }

    [Fact]
    public void A_clean_mesh_scores_100_and_findings_are_ordered_most_serious_first()
    {
        var clean = Analyze(Mains(11, [1, 5]), Mains(12, [1, 5]), Mains(5, [1, 11, 12], Route(Hop(-60))));
        Assert.Equal(100, clean.Score);
        Assert.Empty(clean.Findings.Where(f => f.Severity != FindingSeverity.Info));

        var bad = Analyze(Battery(9, []), Mains(5, [1], Route(Hop(-70))));
        Assert.Equal(FindingSeverity.Problem, bad.Findings[0].Severity);
        Assert.True(bad.Score < 100);
        Assert.Equal(60, bad.Nodes.Single(n => n.Id == 9).Score);
    }

    [Fact]
    public void Links_carry_route_hops_with_their_signal_and_are_drawn_once()
    {
        var route = new RouteStatistics([11], 3, -62, [-71]);
        var a = Analyze(Mains(11, [1, 5]), Mains(5, [1, 11], Route(route, Hop(-70))));

        var main = a.Links.Where(l => l.Kind == MeshLinkKind.Main).ToList();
        Assert.Equal(2, main.Count);
        Assert.Equal((sbyte)-62, main.Single(l => l.From == 1 && l.To == 11).Rssi);
        Assert.Equal((sbyte)-71, main.Single(l => l.From == 11 && l.To == 5).Rssi);
        Assert.All(main, l => Assert.Equal((byte)3, l.DataRate));
        Assert.Equal([(ushort)5], main[0].RoutesOf);
        Assert.Single(a.Links, l => l.Kind == MeshLinkKind.Backup);
        Assert.Single(a.Links, l => l.Kind == MeshLinkKind.Neighbor && l.From == 1 && l.To == 11 || l.Kind == MeshLinkKind.Neighbor && l.From == 11 && l.To == 1);
    }
}
