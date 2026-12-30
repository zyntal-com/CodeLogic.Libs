using System.Security.Cryptography;
using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>Tier E network maintenance: neighbors, routes, SUC, failed nodes, hard reset and learn mode against the mock network.</summary>
public class NetworkTests
{
    private static readonly ZWaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(300),
        Response = TimeSpan.FromMilliseconds(500),
        SendDataCallback = TimeSpan.FromMilliseconds(1000),
        SendDataAbort = TimeSpan.FromMilliseconds(800),
    };

    private static readonly Dictionary<SecurityClass, byte[]> Keys = new()
    {
        [SecurityClass.S2Unauthenticated] = RandomNumberGenerator.GetBytes(16),
        [SecurityClass.S2Authenticated] = RandomNumberGenerator.GetBytes(16),
        [SecurityClass.S0Legacy] = RandomNumberGenerator.GetBytes(16),
    };

    private sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required MockNetwork Network { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZWaveDriver Driver { get; init; }
        public required TestLogger Log { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Driver.DisposeAsync();
            await Host.DisposeAsync();
            await Fake.DisposeAsync();
        }

        /// <summary>A node known to both the mock network and the driver.</summary>
        public MockNode AddNode(ushort id)
        {
            var node = Network.Add(new MockNode(id) { Nif = [CommandClasses.BinarySwitch] });
            Driver.GetOrAddNode(id);
            return node;
        }

        public List<FunctionType> RouteFunctions()
        {
            lock (Network.RouteRequests) return [.. Network.RouteRequests.Select(r => r.Function)];
        }
    }

    private static async Task<Rig> StartAsync()
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        var log = new TestLogger();
        var driver = new ZWaveDriver(host, new ZWaveDriverOptions
        {
            NetworkKeys = Keys,
            ReportTimeout = TimeSpan.FromMilliseconds(500),
            NonceTimeout = TimeSpan.FromMilliseconds(500),
            KexTimeout = TimeSpan.FromSeconds(2),
            KexUserTimeout = TimeSpan.FromSeconds(3),
            S0BootstrapTimeout = TimeSpan.FromSeconds(1),
            MaxSendAttempts = 1,
            JoinBootstrapTimeout = TimeSpan.FromMilliseconds(300),
        }, log);
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        return new Rig { Fake = fake, Network = network, Host = host, Driver = driver, Log = log };
    }

    // ── Neighbors ───────────────────────────────────────────────────────────

    [Fact]
    public async Task A_neighbor_update_completes_after_the_started_stage()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);

        (await rig.Driver.RequestNodeNeighborUpdateAsync(5)).ThrowIfFailure();

        var request = Assert.Single(rig.Fake.Requests, m => m.Function == FunctionType.RequestNodeNeighborUpdate);
        Assert.Equal(5, request.Payload.Span[0]);
    }

    [Fact]
    public async Task A_failed_neighbor_update_and_the_controller_itself_are_errors()
    {
        await using var rig = await StartAsync();

        var failed = await rig.Driver.RequestNodeNeighborUpdateAsync(9);
        Assert.Equal(ZWaveErrors.NeighborUpdateFailed, failed.Error!.Code);

        var self = await rig.Driver.RequestNodeNeighborUpdateAsync(MockNetwork.ControllerId);
        Assert.Equal(DeviceProtocolsErrors.Invalid, self.Error!.Code);
    }

    [Fact]
    public async Task Neighbors_come_from_the_routing_info()
    {
        await using var rig = await StartAsync();
        rig.Network.Neighbors[5] = [1, 3, 9, 200];

        var neighbors = (await rig.Driver.GetNodeNeighborsAsync(5, onlyRepeaters: true)).ValueOrThrow();

        Assert.Equal([1, 3, 9, 200], neighbors);
        var request = Assert.Single(rig.Fake.Requests, m => m.Function == FunctionType.GetRoutingInfo);
        Assert.Equal([5, 0x40, 0], request.Payload.ToArray());
        Assert.Empty((await rig.Driver.GetNodeNeighborsAsync(6)).ValueOrThrow());
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await rig.Driver.GetNodeNeighborsAsync(300)).Error!.Code);
    }

    // ── Return routes ───────────────────────────────────────────────────────

    [Fact]
    public async Task Return_routes_are_assigned_and_deleted()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);
        rig.AddNode(6);

        (await rig.Driver.AssignReturnRoutesAsync(5, 6)).ThrowIfFailure();
        (await rig.Driver.DeleteReturnRoutesAsync(5)).ThrowIfFailure();

        Assert.Equal([FunctionType.AssignReturnRoute, FunctionType.DeleteReturnRoute], rig.RouteFunctions());
        Assert.Equal(5, rig.Network.RouteRequests[0].Payload[0]);
        Assert.Equal(6, rig.Network.RouteRequests[0].Payload[1]);
    }

    [Fact]
    public async Task Return_routes_fail_when_the_node_does_not_ack_or_the_target_is_invalid()
    {
        await using var rig = await StartAsync();
        rig.AddNode(6);

        Assert.Equal(ZWaveErrors.RouteFailed, (await rig.Driver.AssignReturnRoutesAsync(5, 6)).Error!.Code);
        Assert.Equal(ZWaveErrors.RouteFailed, (await rig.Driver.DeleteReturnRoutesAsync(5)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await rig.Driver.AssignReturnRoutesAsync(6, MockNetwork.ControllerId)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await rig.Driver.AssignReturnRoutesAsync(6, 6)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await rig.Driver.DeleteReturnRoutesAsync(300)).Error!.Code);
    }

    [Fact]
    public async Task Suc_return_routes_are_deleted_before_they_are_assigned()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);

        (await rig.Driver.AssignSucReturnRoutesAsync(5)).ThrowIfFailure();
        (await rig.Driver.DeleteSucReturnRoutesAsync(5)).ThrowIfFailure();

        Assert.Equal([FunctionType.DeleteSucReturnRoute, FunctionType.AssignSucReturnRoute, FunctionType.DeleteSucReturnRoute], rig.RouteFunctions());
    }

    [Fact]
    public async Task Suc_return_routes_fail_when_the_node_does_not_ack()
    {
        await using var rig = await StartAsync();

        Assert.Equal(ZWaveErrors.RouteFailed, (await rig.Driver.AssignSucReturnRoutesAsync(5)).Error!.Code);
        Assert.Equal(ZWaveErrors.RouteFailed, (await rig.Driver.DeleteSucReturnRoutesAsync(5)).Error!.Code);
    }

    [Fact]
    public async Task Priority_return_routes_carry_the_repeaters_and_speed()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);

        (await rig.Driver.AssignPriorityReturnRouteAsync(5, 6, [2, 3], ZWaveDataRate.Rate100k)).ThrowIfFailure();
        (await rig.Driver.AssignPrioritySucReturnRouteAsync(5, [], ZWaveDataRate.Rate40k)).ThrowIfFailure();

        Assert.Equal([5, 6, 2, 3, 0, 0, 0x03], rig.Network.RouteRequests[0].Payload[..^1]);
        Assert.Equal([5, 0, 0, 0, 0, 0x02], rig.Network.RouteRequests[1].Payload[..^1]);
    }

    [Fact]
    public async Task Priority_return_routes_reject_bad_arguments_and_unreachable_nodes()
    {
        await using var rig = await StartAsync();

        Assert.Equal(DeviceProtocolsErrors.Invalid,
            (await rig.Driver.AssignPriorityReturnRouteAsync(5, 6, [2, 3, 4, 7, 8], ZWaveDataRate.Rate100k)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid,
            (await rig.Driver.AssignPriorityReturnRouteAsync(5, MockNetwork.ControllerId, [], ZWaveDataRate.Rate100k)).Error!.Code);
        Assert.Equal(ZWaveErrors.RouteFailed, (await rig.Driver.AssignPrioritySucReturnRouteAsync(5, [2], ZWaveDataRate.Rate40k)).Error!.Code);
        Assert.DoesNotContain(FunctionType.AssignPriorityReturnRoute, rig.RouteFunctions());
    }

    // ── Priority routes ─────────────────────────────────────────────────────

    [Fact]
    public async Task A_priority_route_is_set_read_back_and_removed()
    {
        await using var rig = await StartAsync();

        Assert.Null((await rig.Driver.GetPriorityRouteAsync(5)).ValueOrThrow());
        (await rig.Driver.SetPriorityRouteAsync(5, [3, 4], ZWaveDataRate.Rate100k)).ThrowIfFailure();

        var route = (await rig.Driver.GetPriorityRouteAsync(5)).ValueOrThrow();
        Assert.NotNull(route);
        Assert.Equal(RouteKind.Application, route.RouteKind);
        Assert.Equal([3, 4], route.Repeaters);
        Assert.Equal(ZWaveDataRate.Rate100k, route.RouteSpeed);

        (await rig.Driver.RemovePriorityRouteAsync(5)).ThrowIfFailure();
        Assert.Null((await rig.Driver.GetPriorityRouteAsync(5)).ValueOrThrow());
    }

    [Fact]
    public async Task A_priority_route_with_too_many_repeaters_is_rejected()
    {
        await using var rig = await StartAsync();

        var r = await rig.Driver.SetPriorityRouteAsync(5, [2, 3, 4, 6, 7], ZWaveDataRate.Rate100k);

        Assert.Equal(DeviceProtocolsErrors.Invalid, r.Error!.Code);
        Assert.DoesNotContain(rig.Fake.Requests, m => m.Function == FunctionType.SetPriorityRoute);
    }

    // ── Rebuilding routes ───────────────────────────────────────────────────

    [Fact]
    public async Task Rebuilding_routes_updates_neighbors_and_reassigns_return_routes()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);
        rig.AddNode(6);

        // The controller, the node itself and unknown nodes are skipped.
        (await rig.Driver.RebuildNodeRoutesAsync(5, [6, MockNetwork.ControllerId, 5, 99])).ThrowIfFailure();

        Assert.Single(rig.Fake.Requests, m => m.Function == FunctionType.RequestNodeNeighborUpdate);
        Assert.Equal(
            [FunctionType.DeleteSucReturnRoute, FunctionType.AssignSucReturnRoute, FunctionType.DeleteReturnRoute, FunctionType.AssignReturnRoute],
            rig.RouteFunctions());
        Assert.Equal(6, rig.Network.RouteRequests[^1].Payload[1]);
    }

    [Fact]
    public async Task Rebuilding_routes_fails_after_five_neighbor_update_attempts()
    {
        await using var rig = await StartAsync();

        var r = await rig.Driver.RebuildNodeRoutesAsync(5);

        Assert.Equal(ZWaveErrors.RebuildRoutesFailed, r.Error!.Code);
        Assert.Equal(5, rig.Fake.Requests.Count(m => m.Function == FunctionType.RequestNodeNeighborUpdate));
        Assert.Empty(rig.RouteFunctions());
        Assert.Equal(DeviceProtocolsErrors.Invalid, (await rig.Driver.RebuildNodeRoutesAsync(MockNetwork.ControllerId)).Error!.Code);
    }

    [Fact]
    public async Task Rebuilding_routes_of_a_dead_node_stops_when_the_ping_fails()
    {
        await using var rig = await StartAsync();
        rig.Driver.SetStatus(rig.Driver.GetOrAddNode(7), CL.DeviceProtocols.Protocols.ZWave.Nodes.NodeStatus.Dead);

        var r = await rig.Driver.RebuildNodeRoutesAsync(7);

        Assert.Equal(ZWaveErrors.RebuildRoutesFailed, r.Error!.Code);
        Assert.DoesNotContain(rig.Fake.Requests, m => m.Function == FunctionType.RequestNodeNeighborUpdate);
        Assert.Contains(rig.Fake.Requests, m => m.Function == FunctionType.SendData);
    }

    // ── SUC, failed nodes, hard reset ───────────────────────────────────────

    [Fact]
    public async Task The_suc_role_is_given_to_this_controller_and_to_another_one()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);

        (await rig.Driver.SetSucNodeIdAsync(MockNetwork.ControllerId, true, true)).ThrowIfFailure();
        (await rig.Driver.SetSucNodeIdAsync(5, true, false)).ThrowIfFailure();

        var requests = rig.Fake.Requests.Where(m => m.Function == FunctionType.SetSucNodeId).ToList();
        Assert.Equal(new byte[] { (byte)MockNetwork.ControllerId, 0x01, 0x25, 0x01 }, requests[0].Payload[..4].ToArray());
        Assert.Equal(new byte[] { 5, 0x01, 0x25, 0x00 }, requests[1].Payload[..4].ToArray());
    }

    [Fact]
    public async Task The_suc_role_fails_when_the_other_controller_refuses()
    {
        await using var rig = await StartAsync();

        var r = await rig.Driver.SetSucNodeIdAsync(7, true, false);

        Assert.Equal(ZWaveErrors.SetSucFailed, r.Error!.Code);
    }

    [Fact]
    public async Task The_controller_reports_whether_a_node_is_failed()
    {
        await using var rig = await StartAsync();
        rig.Network.FailedNodes.Add(17);

        Assert.True((await rig.Driver.IsFailedNodeAsync(17)).ValueOrThrow());
        Assert.False((await rig.Driver.IsFailedNodeAsync(18)).ValueOrThrow());
    }

    [Fact]
    public async Task IsFailedNode_fails_without_an_answer()
    {
        await using var rig = await StartAsync();
        rig.Fake.HeaderReplies.Enqueue((byte)SerialFrameHeader.Nak);

        Assert.True((await rig.Driver.IsFailedNodeAsync(17)).IsFailure);
    }

    [Fact]
    public async Task A_hard_reset_forgets_every_node()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);
        rig.AddNode(6);
        var removed = new List<ushort>();
        rig.Driver.NodeRemoved += id => { lock (removed) removed.Add(id); };

        (await rig.Driver.HardResetAsync()).ThrowIfFailure();

        Assert.Equal(1, rig.Network.HardResets);
        Assert.Empty(rig.Driver.Nodes);
        Assert.Equal(new ushort[] { 5, 6 }, removed.Order().ToArray());
    }

    [Fact]
    public async Task A_hard_reset_without_the_callback_fails_and_keeps_the_nodes()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);
        rig.Fake.HeaderReplies.Enqueue((byte)SerialFrameHeader.Nak);

        Assert.True((await rig.Driver.HardResetAsync()).IsFailure);
        Assert.True(rig.Driver.Nodes.ContainsKey(5));
    }

    // ── Learn mode ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Joining_a_network_forgets_the_old_nodes_and_reports_the_new_node_id()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);
        rig.Network.JoinAs = 12;
        var joined = new TaskCompletionSource<ushort>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Driver.NetworkJoined += id => joined.TrySetResult(id);

        (await rig.Driver.BeginJoiningNetworkAsync()).ThrowIfFailure();

        Assert.Equal(12, await joined.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(rig.Driver.IsJoiningNetwork);
        Assert.Empty(rig.Driver.Nodes);
        Assert.False(rig.Driver.IsNetworkBusy);
        var request = Assert.Single(rig.Fake.Requests, m => m.Function == FunctionType.SetLearnMode);
        Assert.Equal(0x81, request.Payload.Span[0]);
    }

    [Fact]
    public async Task Learn_mode_blocks_other_operations_until_it_is_stopped()
    {
        await using var rig = await StartAsync();
        rig.AddNode(5);
        var failed = false;
        rig.Driver.JoiningNetworkFailed += () => failed = true;

        (await rig.Driver.BeginJoiningNetworkAsync()).ThrowIfFailure();
        Assert.True(rig.Driver.IsJoiningNetwork);
        Assert.Equal(DeviceProtocolsErrors.Busy, (await rig.Driver.DeleteReturnRoutesAsync(5)).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Busy, (await rig.Driver.BeginJoiningNetworkAsync()).Error!.Code);

        (await rig.Driver.StopJoiningNetworkAsync()).ThrowIfFailure();
        await Task.Delay(100);

        Assert.False(rig.Driver.IsJoiningNetwork);
        Assert.False(failed);
        Assert.True(rig.Driver.Nodes.ContainsKey(5));
        Assert.Equal(0x00, rig.Fake.Requests.Last(m => m.Function == FunctionType.SetLearnMode).Payload.Span[0]);
        (await rig.Driver.DeleteReturnRoutesAsync(5)).ThrowIfFailure();
        Assert.Equal(ZWaveErrors.JoinNetworkFailed, (await rig.Driver.StopJoiningNetworkAsync()).Error!.Code);
    }

    // ── Replacing failed nodes ──────────────────────────────────────────────

    [Fact]
    public async Task A_failed_node_is_replaced_without_security()
    {
        await using var rig = await StartAsync();
        rig.Driver.GetOrAddNode(17).SetSecurityClass(SecurityClass.S2Authenticated, true);
        rig.Network.FailedNodes.Add(17);
        rig.Network.Replacement = new MockNode(17) { Nif = [CommandClasses.BinarySwitch] };
        var removed = new TaskCompletionSource<ushort>(TaskCreationOptions.RunContinuationsAsynchronously);
        var added = new TaskCompletionSource<InclusionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Driver.NodeRemoved += id => removed.TrySetResult(id);
        rig.Driver.NodeAdded += r => added.TrySetResult(r);

        var result = (await rig.Driver.ReplaceFailedNodeAsync(17, new InclusionOptions { Interview = false, Timeout = TimeSpan.FromSeconds(3) }))
            .ValueOrThrow();

        Assert.Equal(17, result.Node.Id);
        Assert.False(result.LowSecurity);
        Assert.Equal(SecurityClass.None, result.Node.HighestSecurityClass);
        Assert.Equal(17, await removed.Task.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.Same(result, await added.Task.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.Same(result.Node, rig.Driver.Nodes[17]);
        Assert.Contains(FunctionType.AssignSucReturnRoute, rig.RouteFunctions());
    }

    [Fact]
    public async Task A_failed_node_is_replaced_with_S2()
    {
        await using var rig = await StartAsync();
        rig.Driver.GetOrAddNode(18);
        rig.Network.FailedNodes.Add(18);
        var node = new MockNode(18) { Nif = [CommandClasses.BinarySwitch] };
        var joiner = new S2Joiner(node, [SecurityClass.S2Unauthenticated]);
        rig.Network.Replacement = node;
        var options = new InclusionOptions
        {
            Strategy = InclusionStrategy.SecurityS2,
            Interview = false,
            Timeout = TimeSpan.FromSeconds(3),
            UserCallbacks = new InclusionUserCallbacks
            {
                GrantSecurityClassesAsync = (r, _) => Task.FromResult<InclusionGrant?>(r),
                ValidateDskAndEnterPinAsync = (_, _) => Task.FromResult<string?>(null),
            },
        };

        var result = (await rig.Driver.ReplaceFailedNodeAsync(18, options)).ValueOrThrow();

        Assert.True(result.Failure is null, $"{result.Failure}\n{rig.Log.All}");
        Assert.Equal(SecurityClass.S2Unauthenticated, result.Node.HighestSecurityClass);
        Assert.Equal([SecurityClass.S2Unauthenticated], joiner.ReceivedKeys);
    }

    [Fact]
    public async Task A_node_that_is_not_on_the_failed_list_is_not_replaced()
    {
        await using var rig = await StartAsync();
        rig.Driver.GetOrAddNode(19);

        var r = await rig.Driver.ReplaceFailedNodeAsync(19, new InclusionOptions { Interview = false, Timeout = TimeSpan.FromSeconds(1) });

        Assert.Equal(DeviceProtocolsErrors.AddFailed, r.Error!.Code);
        Assert.True(rig.Driver.Nodes.ContainsKey(19));
    }

    [Fact]
    public async Task A_node_that_still_responds_is_not_replaced()
    {
        await using var rig = await StartAsync();
        rig.AddNode(20);
        rig.Network.FailedNodes.Add(20);

        var r = await rig.Driver.ReplaceFailedNodeAsync(20, new InclusionOptions { Interview = false, Timeout = TimeSpan.FromSeconds(1) });

        Assert.Equal(DeviceProtocolsErrors.AddFailed, r.Error!.Code);
        Assert.DoesNotContain(rig.Fake.Requests, m => m.Function == FunctionType.ReplaceFailedNode);
    }

    [Fact]
    public async Task Replacing_times_out_when_no_device_joins()
    {
        await using var rig = await StartAsync();
        rig.Network.FailedNodes.Add(21);

        var r = await rig.Driver.ReplaceFailedNodeAsync(21, new InclusionOptions { Interview = false, Timeout = TimeSpan.FromMilliseconds(500) });

        Assert.Equal(DeviceProtocolsErrors.AddFailed, r.Error!.Code);
        Assert.Contains(rig.Fake.Requests, m => m.Function == FunctionType.AddNodeToNetwork && (m.Payload.Span[0] & 0x0F) == 0x05);
        Assert.False(rig.Driver.IsNetworkBusy);
    }
}
