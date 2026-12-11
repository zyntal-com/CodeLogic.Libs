using CL.ZWave;
using CL.ZWave.Cc;
using CL.ZWave.Cc.Management;
using CL.ZWave.Core;
using CL.ZWave.Driver;
using CL.ZWave.Mesh;
using CL.ZWave.Nodes;
using CL.ZWave.Serial.Host;
using CodeLogic.Core.Results;
using ZWave.Tests.Mocks;

namespace ZWave.Tests;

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
}
