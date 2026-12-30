using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Mesh;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Results;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>Route statistics from transmit reports, neighbour tables and move detection.</summary>
public class MeshStatisticsTests
{
    private sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required MockNetwork Network { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZWaveDriver Driver { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Driver.DisposeAsync();
            await Host.DisposeAsync();
            await Fake.DisposeAsync();
        }

        public (MockNode Mock, ZWaveNode Node) AddNode(ushort id, MockRoute? route = null)
        {
            var mock = Network.Add(new MockNode(id) { Route = route });
            var node = Driver.GetOrAddNode(id);
            node.Protocol = new NodeProtocolInfo { IsListening = true, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
            node.InterviewStage = InterviewStage.Complete;
            node.Status = NodeStatus.Alive;
            return (mock, node);
        }

        public async Task<Result> PingAsync(ushort id)
        {
            var r = await Driver.SendCommandAsync(new NoOperation { NodeId = id }, new SendCommandOptions { NoReport = true });
            return r.IsSuccess ? Result.Success() : r.Error!;
        }
    }

    private static async Task<Rig> StartAsync()
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, new ZWaveTimeouts { Ack = TimeSpan.FromMilliseconds(300), Response = TimeSpan.FromMilliseconds(500), SendDataCallback = TimeSpan.FromMilliseconds(1000), SendDataAbort = TimeSpan.FromMilliseconds(800) });
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZWaveDriver(host, new ZWaveDriverOptions { ReportTimeout = TimeSpan.FromMilliseconds(300), SleepAfterIdle = TimeSpan.FromMilliseconds(200) });
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        return new Rig { Fake = fake, Network = network, Host = host, Driver = driver };
    }

    // ── Statistics ──────────────────────────────────────────────────────────

    [Fact]
    public async Task A_transmit_report_becomes_the_last_working_route_with_signal_and_round_trip()
    {
        await using var rig = await StartAsync();
        var (_, node) = rig.AddNode(5, new MockRoute([11], -72, [-60], Speed: 3, TxTicks: 4));

        (await rig.PingAsync(5)).ThrowIfFailure();

        var s = node.Statistics;
        Assert.Equal(1, s.CommandsTx);
        Assert.Equal(40, s.RoundTripMs);
        Assert.Equal((sbyte)-72, s.Rssi);
        var lwr = s.Lwr!;
        Assert.Equal([(byte)11], lwr.Repeaters);
        Assert.Equal((byte)3, lwr.DataRate);
        Assert.Equal((sbyte)-72, lwr.Rssi);
        Assert.Equal([(sbyte)-60], lwr.RepeaterRssi);
        Assert.Equal(2, lwr.Hops);
        Assert.Null(s.Nlwr);
        Assert.NotNull(s.UpdatedAt);
    }

    [Fact]
    public async Task A_new_route_pushes_the_old_one_to_nlwr_and_only_a_changed_route_raises_the_event()
    {
        await using var rig = await StartAsync();
        var (mock, node) = rig.AddNode(5, new MockRoute([], -60));
        var changes = 0;
        rig.Driver.NodeRoutesChanged += _ => changes++;

        (await rig.PingAsync(5)).ThrowIfFailure();
        Assert.Equal(1, changes); // the first route is a change from nothing
        (await rig.PingAsync(5)).ThrowIfFailure();
        Assert.Equal(1, changes); // same route, only the counters move

        mock.Route = new MockRoute([6], -75);
        (await rig.PingAsync(5)).ThrowIfFailure();
        Assert.Equal(2, changes);
        Assert.Equal([(byte)6], node.Statistics.Lwr!.Repeaters);
        Assert.Empty(node.Statistics.Nlwr!.Repeaters);
    }

    [Fact]
    public async Task The_signal_is_smoothed_and_frames_without_acknowledgement_are_counted_as_dropped()
    {
        await using var rig = await StartAsync();
        var (mock, node) = rig.AddNode(5, new MockRoute([], -60));
        await rig.PingAsync(5);
        mock.Route = new MockRoute([], -80);
        await rig.PingAsync(5);
        Assert.Equal((sbyte)-65, node.Statistics.Rssi); // 0.75 * -60 + 0.25 * -80

        mock.Acks = false;
        var r = await rig.Driver.SendCommandAsync(new NoOperation { NodeId = 5 }, new SendCommandOptions { NoReport = true, MaxSendAttempts = 1 });
        Assert.True(r.IsFailure);
        Assert.Equal(1, node.Statistics.CommandsDroppedTx);
        Assert.Equal(2, node.Statistics.CommandsTx);
    }

    [Fact]
    public async Task Frames_from_a_node_are_counted()
    {
        await using var rig = await StartAsync();
        var (_, node) = rig.AddNode(5);
        rig.Network.SendToController(5, [0x25, 0x03, 0xFF]);
        await Task.Delay(200);
        Assert.Equal(1, node.Statistics.CommandsRx);
    }

    // ── Moved ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_direct_node_that_now_needs_a_repeater_is_marked_as_moved()
    {
        await using var rig = await StartAsync();
        var (mock, node) = rig.AddNode(5, new MockRoute([], -55));
        var moved = new List<ZWaveNode>();
        rig.Driver.NodeMoveSuspected += moved.Add;
        await rig.PingAsync(5);
        Assert.Null(node.MoveSuspicion);

        mock.Route = new MockRoute([11], -80);
        await rig.PingAsync(5);

        Assert.Same(node, Assert.Single(moved));
        Assert.Contains("directly", Assert.Single(node.MoveSuspicion!.Reasons));
    }

    [Fact]
    public async Task A_changed_route_alone_is_not_a_move_but_with_a_big_signal_shift_it_is()
    {
        await using var rig = await StartAsync();
        var (mock, node) = rig.AddNode(5, new MockRoute([11], -60));
        await rig.PingAsync(5);
        mock.Route = new MockRoute([12], -65); // 5 dB: normal route adaptation
        await rig.PingAsync(5);
        Assert.Null(node.MoveSuspicion);

        mock.Route = new MockRoute([13], -92); // 27 dB
        await rig.PingAsync(5);
        Assert.NotNull(node.MoveSuspicion);
    }

    [Fact]
    public async Task Rebuilding_the_routes_clears_the_move_mark()
    {
        await using var rig = await StartAsync();
        var (mock, node) = rig.AddNode(5, new MockRoute([], -55));
        await rig.PingAsync(5);
        mock.Route = new MockRoute([11], -80);
        await rig.PingAsync(5);
        Assert.NotNull(node.MoveSuspicion);

        (await rig.Driver.RebuildNodeRoutesAsync(5)).ThrowIfFailure();

        Assert.Null(node.MoveSuspicion);
    }

    [Theory]
    [InlineData(new ushort[] { 1, 5, 7 }, new ushort[] { 1, 5, 7 }, false)]            // unchanged
    [InlineData(new ushort[] { 1, 5, 7 }, new ushort[] { 1, 5, 7, 11 }, false)]        // one more neighbour: 3 of 4 the same
    [InlineData(new ushort[] { 1, 5, 7 }, new ushort[] { 1, 12, 13 }, true)]           // none of the old ones left
    [InlineData(new ushort[] { 1, 5, 7, 8 }, new ushort[] { 1, 5 }, true)]             // lost most of them
    [InlineData(new ushort[] { 1 }, new ushort[] { 1, 5, 7 }, false)]                  // only the controller before: learning, not moving
    [InlineData(new ushort[] { }, new ushort[] { 1, 5, 7 }, false)]                    // empty before
    public void Neighbour_tables_are_compared_without_the_controller(ushort[] before, ushort[] after, bool moved)
    {
        var reasons = MoveDetector.FromNeighbors(before, after, controllerId: 1);
        Assert.Equal(moved, reasons.Count > 0);
    }

    [Fact]
    public void An_unknown_previous_table_never_shows_a_move()
    {
        Assert.Empty(MoveDetector.FromNeighbors(null, [1, 5], 1));
    }

    // ── Neighbour tables ────────────────────────────────────────────────────

    [Fact]
    public async Task Refreshing_the_neighbours_stores_every_table_and_is_limited_to_once_a_minute()
    {
        await using var rig = await StartAsync();
        var (_, five) = rig.AddNode(5);
        var (_, six) = rig.AddNode(6);
        rig.Network.Neighbors[5] = [1, 6];
        rig.Network.Neighbors[6] = [1, 5, 11];
        NeighborsRefreshedEventArgs? seen = null;
        rig.Driver.NeighborsRefreshed += e => seen = e;

        var n = await rig.Driver.RefreshNeighborsAsync();

        Assert.True(n.IsSuccess);
        Assert.Equal<ushort>([1, 6], five.Neighbors!);
        Assert.Equal<ushort>([1, 5, 11], six.Neighbors!);
        Assert.NotNull(five.NeighborsUpdatedAt);
        Assert.Equal(n.Value, seen!.Nodes);

        Assert.True((await rig.Driver.RefreshNeighborsAsync()).IsFailure);          // too soon
        Assert.True((await rig.Driver.RefreshNeighborsAsync(force: true)).IsSuccess);
    }

    [Fact]
    public async Task A_neighbour_table_that_changed_a_lot_marks_the_node_as_moved()
    {
        await using var rig = await StartAsync();
        var (_, node) = rig.AddNode(5);
        rig.Network.Neighbors[5] = [1, 6, 7];
        await rig.Driver.RefreshNeighborsAsync();
        Assert.Null(node.MoveSuspicion);

        rig.Network.Neighbors[5] = [1, 12, 13];
        NeighborsRefreshedEventArgs? seen = null;
        rig.Driver.NeighborsRefreshed += e => seen = e;
        await rig.Driver.RefreshNeighborsAsync(force: true);

        Assert.NotNull(node.MoveSuspicion);
        Assert.Contains((ushort)5, seen!.Moved);
        Assert.Contains("neighbours", node.MoveSuspicion!.Reasons[0], StringComparison.Ordinal);
    }

    // ── Cache ───────────────────────────────────────────────────────────────

    [Fact]
    public void Statistics_neighbours_and_the_move_mark_survive_the_cache()
    {
        var node = new ZWaveNode(5);
        var at = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
        node.UpdateStatistics(_ => new NodeStatistics(10, 2, 7, 30, -70,
            new RouteStatistics([11], 3, -72, [-60], (11, 5)), new RouteStatistics([], 2, -55, []), at));
        node.Neighbors = [1, 11];
        node.NeighborsUpdatedAt = at;
        node.MoveSuspicion = new MoveSuspicion(at, ["It moved."]);

        var json = NetworkCache.Serialize(0xC0FFEE01, [node]);
        var restored = Assert.Single(NetworkCache.Deserialize(json, 0xC0FFEE01).ValueOrThrow());

        Assert.Equal(node.Statistics.CommandsTx, restored.Statistics.CommandsTx);
        Assert.Equal(node.Statistics.Rssi, restored.Statistics.Rssi);
        Assert.Equal(at, restored.Statistics.UpdatedAt);
        Assert.True(restored.Statistics.Lwr!.SameShape(node.Statistics.Lwr));
        Assert.Equal([(sbyte)-60], restored.Statistics.Lwr!.RepeaterRssi);
        Assert.Equal(((byte)11, (byte)5), restored.Statistics.Lwr.FailedBetween!.Value);
        Assert.True(restored.Statistics.Nlwr!.SameShape(node.Statistics.Nlwr));
        Assert.Equal<ushort>([1, 11], restored.Neighbors!);
        Assert.Equal(at, restored.NeighborsUpdatedAt);
        Assert.Equal(["It moved."], restored.MoveSuspicion!.Reasons);
    }

    // ── Snapshot, link test, heal ───────────────────────────────────────────

    [Fact]
    public async Task The_snapshot_describes_repeaters_batteries_and_names_and_the_driver_can_analyze_it()
    {
        await using var rig = await StartAsync();
        var (_, mains) = rig.AddNode(5);
        var (_, sleeper) = rig.AddNode(6);
        sleeper.Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
        sleeper.SetValue(CL.DeviceProtocols.Protocols.ZWave.Cc.Management.BatteryCc.Level(), 64);
        sleeper.SetValue(CL.DeviceProtocols.Protocols.ZWave.Cc.Management.WakeUpCc.WakeUpInterval, 300);
        mains.Neighbors = [];

        var snap = rig.Driver.GetMeshSnapshot();

        Assert.Equal(MockNetwork.ControllerId, snap.ControllerId);
        Assert.Contains(snap.Nodes, n => n.IsController);
        var m = snap.Nodes.Single(n => n.Id == 5);
        Assert.True(m.IsRepeater);
        Assert.False(m.IsSleeping);
        var b = snap.Nodes.Single(n => n.Id == 6);
        Assert.False(b.IsRepeater);
        Assert.True(b.IsSleeping);
        Assert.Equal((64, 300), (b.BatteryPercent, b.WakeUpIntervalSeconds));
        Assert.Equal("Node 5", m.Name);
        Assert.Contains(rig.Driver.AnalyzeMesh().Findings, f => f.Code == "isolated" && f.Nodes[0] == 5);
    }

    [Fact]
    public async Task The_link_test_reports_success_rate_timing_route_and_refuses_a_sleeping_node()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5, new MockRoute([11], -70, [-60], TxTicks: 2));

        var r = (await rig.Driver.TestLinkAsync(5, 4)).ValueOrThrow();

        Assert.Equal((4, 4), (r.Sent, r.Acknowledged));
        Assert.Equal(1.0, r.SuccessRate);
        Assert.NotNull(r.AvgMs);
        Assert.Equal([(byte)11], r.Route!.Repeaters);
        Assert.Equal((sbyte)-70, r.Rssi);

        var (_, sleeper) = rig.AddNode(6);
        sleeper.Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
        sleeper.Status = NodeStatus.Asleep;
        Assert.True((await rig.Driver.TestLinkAsync(6)).IsFailure);
        Assert.True((await rig.Driver.TestLinkAsync(99)).IsFailure);
    }

    [Fact]
    public async Task A_link_test_counts_frames_the_node_does_not_acknowledge()
    {
        await using var rig = await StartAsync();
        var (mock, _) = rig.AddNode(5);
        mock.Acks = false;
        var r = (await rig.Driver.TestLinkAsync(5, 3)).ValueOrThrow();
        Assert.Equal((3, 0), (r.Sent, r.Acknowledged));
        Assert.Null(r.AvgMs);
    }

    [Fact]
    public async Task Healing_rebuilds_the_routes_of_every_node_and_reads_the_neighbours_afterwards()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);
        rig.AddNode(6);
        var steps = new List<HealProgress>();

        var r = (await rig.Driver.HealNetworkAsync(progress: new Progress<HealProgress>(steps.Add))).ValueOrThrow();
        await Task.Delay(100);

        Assert.Equal(2, r.Succeeded);
        Assert.False(r.Cancelled);
        Assert.Equal(2, rig.Fake.Requests.Count(m => m.Function == FunctionType.RequestNodeNeighborUpdate));
        Assert.NotNull(rig.Driver.Nodes[5].NeighborsUpdatedAt);
        Assert.Contains(steps, s => s.Message == "Done");
        Assert.False(rig.Driver.IsHealing);
    }

    [Fact]
    public async Task Healing_can_be_limited_to_flagged_nodes_and_skips_dead_ones()
    {
        await using var rig = await StartAsync();
        var (_, five) = rig.AddNode(5);
        rig.AddNode(6);
        var (_, seven) = rig.AddNode(7);
        seven.Status = NodeStatus.Dead;
        five.MoveSuspicion = new MoveSuspicion(DateTimeOffset.UtcNow, ["It moved."]);

        var r = (await rig.Driver.HealNetworkAsync(new HealOptions { OnlyFlagged = true })).ValueOrThrow();

        Assert.Equal(HealNodeStatus.Succeeded, r.Nodes.Single(n => n.NodeId == 5).Status);
        Assert.Equal(HealNodeStatus.Skipped, r.Nodes.Single(n => n.NodeId == 6).Status);
        Assert.Equal(HealNodeStatus.Skipped, r.Nodes.Single(n => n.NodeId == 7).Status);
        Assert.Null(five.MoveSuspicion); // rebuilt, so the mark is gone
        Assert.Single(rig.Fake.Requests, m => m.Function == FunctionType.RequestNodeNeighborUpdate);
    }

    [Fact]
    public async Task A_sleeping_node_is_healed_when_it_wakes_and_skipped_when_sleepers_are_excluded()
    {
        await using var rig = await StartAsync();
        var (mock, sleeper) = rig.AddNode(6);
        sleeper.Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
        sleeper.Status = NodeStatus.Asleep;

        var skipped = (await rig.Driver.HealNetworkAsync(new HealOptions { IncludeSleeping = false })).ValueOrThrow();
        Assert.Equal(HealNodeStatus.Skipped, Assert.Single(skipped.Nodes).Status);

        var seen = new System.Collections.Concurrent.ConcurrentQueue<HealProgress>();
        var run = rig.Driver.HealNetworkAsync(new HealOptions { SleepingWait = TimeSpan.FromSeconds(10) }, new Progress<HealProgress>(seen.Enqueue));
        await Task.Delay(300);
        Assert.True(rig.Driver.IsHealing);
        Assert.True(sleeper.WaitingForWakeUp);
        mock.WakeUp();
        var r = (await run.WaitAsync(TimeSpan.FromSeconds(10))).ValueOrThrow();
        await Task.Delay(100);

        Assert.Equal(HealNodeStatus.Succeeded, Assert.Single(r.Nodes).Status);
        Assert.Contains(seen, p => p.Waiting is { } w && w.SequenceEqual([(ushort)6]));
        Assert.Empty(seen.Last(p => p.Message == "Done").Waiting!);
    }

    [Fact]
    public async Task A_sleeping_node_that_does_not_wake_in_time_is_reported_and_only_one_run_goes_at_a_time()
    {
        await using var rig = await StartAsync();
        var (_, sleeper) = rig.AddNode(6);
        sleeper.Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
        sleeper.Status = NodeStatus.Asleep;

        var first = rig.Driver.HealNetworkAsync(new HealOptions { SleepingWait = TimeSpan.FromMilliseconds(600) });
        await Task.Delay(150);
        var second = await rig.Driver.HealNetworkAsync();
        Assert.True(second.IsFailure);

        var r = (await first.WaitAsync(TimeSpan.FromSeconds(10))).ValueOrThrow();
        Assert.Equal(HealNodeStatus.NotAwake, Assert.Single(r.Nodes).Status);
        Assert.Equal(1, r.Failed);
    }

    [Fact]
    public async Task Cancelling_a_heal_reports_the_nodes_that_were_not_reached()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);
        rig.AddNode(6);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var r = (await rig.Driver.HealNetworkAsync(cancellationToken: cts.Token)).ValueOrThrow();

        Assert.True(r.Cancelled);
        Assert.All(r.Nodes, n => Assert.Equal(HealNodeStatus.Cancelled, n.Status));
        Assert.DoesNotContain(rig.Fake.Requests, m => m.Function == FunctionType.RequestNodeNeighborUpdate);
    }

    [Fact]
    public async Task A_route_change_after_our_own_rebuild_or_for_a_node_without_neighbours_is_not_a_move()
    {
        await using var rig = await StartAsync();
        var (mock, node) = rig.AddNode(5);

        node.Neighbors = [];                       // no neighbours: the old "direct" route tells nothing
        mock.Route = new MockRoute([], -60);
        await rig.PingAsync(5);
        mock.Route = new MockRoute([7], -60);
        await rig.PingAsync(5);
        Assert.Null(node.MoveSuspicion);

        node.Neighbors = [1, 7];                   // now it has neighbours, but we just rebuilt its routes
        node.RoutesChangedByUsAt = DateTimeOffset.UtcNow;
        mock.Route = new MockRoute([], -60);
        await rig.PingAsync(5);
        mock.Route = new MockRoute([11], -60);
        await rig.PingAsync(5);
        Assert.Null(node.MoveSuspicion);

        node.Neighbors = [7];
        node.RoutesChangedByUsAt = DateTimeOffset.UtcNow.AddHours(-7);   // long ago and the controller lost it: a real change counts again
        mock.Route = new MockRoute([], -60);
        await rig.PingAsync(5);
        mock.Route = new MockRoute([11], -60);
        await rig.PingAsync(5);
        Assert.NotNull(node.MoveSuspicion);
    }

    [Fact]
    public async Task A_detour_is_not_a_move_while_the_controller_still_lists_the_node()
    {
        await using var rig = await StartAsync();
        var (mock, node) = rig.AddNode(5, new MockRoute([], -60));
        node.Neighbors = [1, 7];
        await rig.PingAsync(5);
        mock.Route = new MockRoute([7], -60);
        await rig.PingAsync(5);
        Assert.Null(node.MoveSuspicion);

        node.Neighbors = [7];                      // the controller no longer hears it: now it counts
        mock.Route = new MockRoute([], -60);
        await rig.PingAsync(5);
        mock.Route = new MockRoute([7], -60);
        await rig.PingAsync(5);
        Assert.NotNull(node.MoveSuspicion);
    }

    [Fact]
    public async Task A_rebuild_that_stopped_carries_on_where_it_was_when_the_node_wakes_again()
    {
        await using var rig = await StartAsync();
        var (mock, sleeper) = rig.AddNode(6);
        sleeper.Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
        sleeper.Status = NodeStatus.Asleep;
        mock.Acks = false;                         // the first wake-up: the node does not take part

        var seen = new System.Collections.Concurrent.ConcurrentQueue<HealProgress>();
        var run = rig.Driver.HealNetworkAsync(new HealOptions { SleepingWait = TimeSpan.FromSeconds(20), WakeUpRounds = 3 }, new Progress<HealProgress>(seen.Enqueue));
        await Task.Delay(300);
        mock.WakeUp();                             // round 1 fails
        await Task.Delay(1500);
        mock.Acks = true;
        mock.WakeUp();                             // round 2 works

        var r = (await run.WaitAsync(TimeSpan.FromSeconds(30))).ValueOrThrow();
        await Task.Delay(100);

        Assert.Equal(HealNodeStatus.Succeeded, Assert.Single(r.Nodes).Status);
        Assert.Contains(seen, p => p.Message.Contains("again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_sleeper_that_never_finishes_is_reported_as_failed_after_its_wake_up_rounds()
    {
        await using var rig = await StartAsync();
        var (mock, sleeper) = rig.AddNode(6);
        sleeper.Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
        sleeper.Status = NodeStatus.Asleep;
        mock.Acks = false;

        var run = rig.Driver.HealNetworkAsync(new HealOptions { SleepingWait = TimeSpan.FromSeconds(20), WakeUpRounds = 2 });
        for (var i = 0; i < 2; i++)
        {
            await Task.Delay(1500);
            mock.WakeUp();
        }

        var r = (await run.WaitAsync(TimeSpan.FromSeconds(30))).ValueOrThrow();
        Assert.Equal(HealNodeStatus.Failed, Assert.Single(r.Nodes).Status);
    }
}
