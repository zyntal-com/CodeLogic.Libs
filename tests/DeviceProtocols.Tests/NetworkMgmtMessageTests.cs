using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>
/// Network management Serial API codecs (tier E). zwave-js has byte vectors only for SetLearnMode; the other payloads
/// follow the zwave-js serializers and parsers field by field.
/// </summary>
public class NetworkMgmtMessageTests
{
    private static readonly SerialApiContext Short = new();
    private static readonly SerialApiContext Long = new() { NodeIdType = NodeIdType.Long };

    private static SerialMessage Response(FunctionType function, string hex) => new(MessageType.Response, function, Convert.FromHexString(hex));

    private static SerialMessage Request(FunctionType function, string hex) => new(MessageType.Request, function, Convert.FromHexString(hex));

    private static string PayloadOf(SerialApiRequest request, SerialApiContext? context = null) =>
        Convert.ToHexString(request.ToMessage(context ?? Short).Payload.Span);

    private static T Unsolicited<T>(SerialMessage message, SerialApiContext? context = null) =>
        Assert.IsType<T>(MessageRegistry.ParseUnsolicited(message, context ?? Short).ValueOrThrow());

    // ── AddNodeToNetwork ────────────────────────────────────────────────────────

    [Fact]
    public void AddNode_encodes_mode_flags_and_callback()
    {
        var start = new AddNodeToNetworkRequest(AddNodeType.Any);
        start.CallbackId = 0x11;
        Assert.Equal("C111", PayloadOf(start));
        Assert.Equal(MessagePriority.Controller, start.Priority);
        Assert.False(start.ExpectsResponse);
        Assert.True(start.ExpectsCallback);

        var plain = new AddNodeToNetworkRequest(AddNodeType.EndNode, highPower: false, networkWide: false);
        plain.CallbackId = 2;
        Assert.Equal("0302", PayloadOf(plain));

        // zwave-js stops after a failure with callback ID 0 and waits for nothing.
        var stop = new AddNodeToNetworkRequest(AddNodeType.Stop, waitForCallback: false);
        Assert.False(stop.ExpectsCallback);
        Assert.False(stop.NeedsCallbackId);
        Assert.Equal("C500", PayloadOf(stop));

        Assert.Throws<ArgumentException>(() => new AddNodeToNetworkRequest(AddNodeType.SmartStartDsk));
    }

    [Fact]
    public void AddNode_start_expects_Ready_or_Failed_and_stop_expects_Done_or_Failed()
    {
        var start = new AddNodeToNetworkRequest(AddNodeType.Any) { CallbackId = 0x11 };
        Assert.True(start.IsExpectedCallback(Request(FunctionType.AddNodeToNetwork, "1101")));
        Assert.True(start.IsExpectedCallback(Request(FunctionType.AddNodeToNetwork, "1107")));
        Assert.False(start.IsExpectedCallback(Request(FunctionType.AddNodeToNetwork, "1102")));
        Assert.False(start.IsExpectedCallback(Request(FunctionType.AddNodeToNetwork, "1201")));

        var stop = new AddNodeToNetworkRequest(AddNodeType.Stop) { CallbackId = 0x12 };
        Assert.True(stop.IsExpectedCallback(Request(FunctionType.AddNodeToNetwork, "12060500")));
        Assert.False(stop.IsExpectedCallback(Request(FunctionType.AddNodeToNetwork, "1201")));

        var ready = Assert.IsType<AddNodeStatusReport>(start.ParseCallback(Request(FunctionType.AddNodeToNetwork, "1101"), Short));
        Assert.Equal(AddNodeStatus.Ready, ready.Status);
        Assert.True(ready.IsOk);
        Assert.False(Assert.IsType<AddNodeStatusReport>(start.ParseCallback(Request(FunctionType.AddNodeToNetwork, "1107"), Short)).IsOk);
    }

    [Fact]
    public void AddNode_status_reports_carry_node_info_or_node_ID()
    {
        // Adding an end node: node 6, length 7, basic 4, generic 0x10, specific 1, CCs 5E 86 + mark + 20.
        var adding = Unsolicited<AddNodeStatusReport>(Request(FunctionType.AddNodeToNetwork, "1103" + "06" + "07" + "041001" + "5E86EF20"));
        Assert.Equal(AddNodeStatus.AddingEndNode, adding.Status);
        Assert.Equal((ushort)6, adding.NodeId);
        Assert.Equal(new DeviceClass(0x04, 0x10, 0x01), adding.NodeInfo!.DeviceClass);
        Assert.Equal([CommandClasses.ZWavePlusInfo, CommandClasses.Version], adding.NodeInfo.CommandClasses.Supported);
        Assert.Equal([CommandClasses.Basic], adding.NodeInfo.CommandClasses.Controlled);

        var addingLr = Unsolicited<AddNodeStatusReport>(Request(FunctionType.AddNodeToNetwork, "1104" + "0101" + "03" + "020C00"), Long);
        Assert.Equal(AddNodeStatus.AddingController, addingLr.Status);
        Assert.Equal((ushort)257, addingLr.NodeId);

        var done = Unsolicited<AddNodeStatusReport>(Request(FunctionType.AddNodeToNetwork, "120606"));
        Assert.Equal(AddNodeStatus.Done, done.Status);
        Assert.Equal((ushort)6, done.NodeId);
        Assert.Null(done.NodeInfo);
        Assert.Null(Unsolicited<AddNodeStatusReport>(Request(FunctionType.AddNodeToNetwork, "1206")).NodeId);

        Assert.Equal(AddNodeStatus.ProtocolDone, Unsolicited<AddNodeStatusReport>(Request(FunctionType.AddNodeToNetwork, "1105")).Status);
        // Adding without the node information is malformed.
        Assert.True(MessageRegistry.ParseUnsolicited(Request(FunctionType.AddNodeToNetwork, "1103"), Short).IsFailure);
    }

    [Fact]
    public void AddNodeDsk_derives_home_IDs_and_sets_the_Long_Range_flag()
    {
        var dsk = Dsk.Parse("51525-35455-41424-34445-31323-33435-21222-32425").ValueOrThrow();
        // DSK bytes 8–11 = 7A 5B 82 9B → NWI top bits set, bit 0 cleared: FA 5B 82 9A.
        Assert.Equal("FA5B829A", Convert.ToHexString(Dsk.NwiHomeId(dsk)));
        // DSK bytes 12–15 = 52 E6 7E A9 → top bits cleared, bit 0 set: 12 E6 7E A9.
        Assert.Equal("12E67EA9", Convert.ToHexString(Dsk.AuthHomeId(dsk)));

        var request = AddNodeDskToNetworkRequest.FromDsk(dsk);
        request.CallbackId = 0x21;
        Assert.Equal("C821" + "FA5B829A" + "12E67EA9", PayloadOf(request));

        var lr = AddNodeDskToNetworkRequest.FromDsk(dsk, ZWaveProtocol.LongRange, highPower: false, networkWide: false);
        lr.CallbackId = 0x22;
        Assert.Equal("2822" + "FA5B829A" + "12E67EA9", PayloadOf(lr));
        Assert.True(lr.IsExpectedCallback(Request(FunctionType.AddNodeToNetwork, "2201")));
        Assert.False(lr.IsExpectedCallback(Request(FunctionType.AddNodeToNetwork, "2205")));

        Assert.Throws<ArgumentException>(() => new AddNodeDskToNetworkRequest(new byte[3], new byte[4]));
    }

    [Fact]
    public void SmartStart_listen_has_no_callback()
    {
        var request = new EnableSmartStartListenRequest();
        Assert.Equal("4900", PayloadOf(request));
        Assert.False(request.ExpectsCallback);
        Assert.False(request.NeedsCallbackId);
    }

    [Fact]
    public void Neighbor_discovery_timeout_follows_the_programmers_guide()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(76000 + 10 * 217 + 2 * 3517), NeighborDiscovery.Timeout(10, 2, 15, NodeType.EndNode));
        Assert.Equal(TimeSpan.FromMilliseconds(76000 + 10 * 217 + 2 * 3517 + 15 * 732), NeighborDiscovery.Timeout(10, 2, 15, NodeType.Controller));
    }

    // ── RemoveNodeFromNetwork ───────────────────────────────────────────────────

    [Fact]
    public void RemoveNode_encodes_and_accepts_the_0x05_quirk_only_on_stop()
    {
        var start = new RemoveNodeFromNetworkRequest(RemoveNodeType.Any) { CallbackId = 0x31 };
        Assert.Equal("C131", PayloadOf(start));
        Assert.True(start.IsExpectedCallback(Request(FunctionType.RemoveNodeFromNetwork, "3101")));
        Assert.False(start.IsExpectedCallback(Request(FunctionType.RemoveNodeFromNetwork, "3105")));

        var stop = new RemoveNodeFromNetworkRequest(RemoveNodeType.Stop) { CallbackId = 0x32 };
        Assert.Equal("C532", PayloadOf(stop));
        Assert.True(stop.IsExpectedCallback(Request(FunctionType.RemoveNodeFromNetwork, "3206")));
        Assert.True(stop.IsExpectedCallback(Request(FunctionType.RemoveNodeFromNetwork, "3205")));
        Assert.True(stop.IsExpectedCallback(Request(FunctionType.RemoveNodeFromNetwork, "3207")));
        Assert.False(stop.IsExpectedCallback(Request(FunctionType.RemoveNodeFromNetwork, "3201")));

        var quirk = Assert.IsType<RemoveNodeStatusReport>(stop.ParseCallback(Request(FunctionType.RemoveNodeFromNetwork, "3205"), Short));
        Assert.Equal(RemoveNodeStatus.Reserved0x05, quirk.Status);
        Assert.True(quirk.IsOk);

        Assert.Equal("4500", PayloadOf(new RemoveNodeFromNetworkRequest(RemoveNodeType.Stop, highPower: false, waitForCallback: false)));
    }

    [Fact]
    public void RemoveNode_status_reports_carry_the_node_ID_while_removing()
    {
        var removing = Unsolicited<RemoveNodeStatusReport>(Request(FunctionType.RemoveNodeFromNetwork, "310307"));
        Assert.Equal(RemoveNodeStatus.RemovingEndNode, removing.Status);
        Assert.Equal((ushort)7, removing.NodeId);

        var removingLr = Unsolicited<RemoveNodeStatusReport>(Request(FunctionType.RemoveNodeFromNetwork, "31040102"), Long);
        Assert.Equal(RemoveNodeStatus.RemovingController, removingLr.Status);
        Assert.Equal((ushort)258, removingLr.NodeId);

        var found = Unsolicited<RemoveNodeStatusReport>(Request(FunctionType.RemoveNodeFromNetwork, "3102"));
        Assert.Null(found.NodeId);
        Assert.False(Unsolicited<RemoveNodeStatusReport>(Request(FunctionType.RemoveNodeFromNetwork, "3107")).IsOk);
    }

    // ── SetLearnMode (zwave-js SetLearnModeMessages.test.ts) ────────────────────

    [Fact]
    public void SetLearnMode_callback_parses_a_16_bit_node_ID()
    {
        var frame = SerialMessage.Parse(Convert.FromHexString("010800508c0100190033")).ValueOrThrow();
        var r = Unsolicited<SetLearnModeCallback>(frame, Long);
        Assert.Equal(0x8C, r.CallbackId);
        Assert.Equal(LearnModeStatus.Started, r.Status);
        Assert.Equal(25, r.AssignedNodeId);
        Assert.Equal(0, r.StatusMessage.Length);
    }

    [Fact]
    public void SetLearnMode_callback_parses_an_8_bit_node_ID()
    {
        var frame = SerialMessage.Parse(Convert.FromHexString("0107005001051900b5")).ValueOrThrow();
        var r = Unsolicited<SetLearnModeCallback>(frame, Short);
        Assert.Equal(LearnModeStatus.ProtocolDone, r.Status);
        Assert.Equal(25, r.AssignedNodeId);
        Assert.Equal(0, r.StatusMessage.Length);
        Assert.True(r.IsOk);
    }

    [Theory]
    [InlineData(NodeIdType.Short)]
    [InlineData(NodeIdType.Long)]
    public void SetLearnMode_callback_round_trips(NodeIdType nodeIdType)
    {
        var payload = SetLearnModeCallback.Encode(7, LearnModeStatus.Completed, 26, [0xAA, 0xBB], nodeIdType);
        var r = SetLearnModeCallback.Parse(new SerialMessage(MessageType.Request, FunctionType.SetLearnMode, payload),
            new SerialApiContext { NodeIdType = nodeIdType });
        Assert.Equal(7, r.CallbackId);
        Assert.Equal(LearnModeStatus.Completed, r.Status);
        Assert.Equal(26, r.AssignedNodeId);
        Assert.Equal([0xAA, 0xBB], r.StatusMessage.ToArray());
    }

    [Fact]
    public void SetLearnMode_request_and_response()
    {
        var request = new SetLearnModeRequest(LearnModeIntent.Inclusion) { CallbackId = 3 };
        Assert.Equal("8103", PayloadOf(request));
        Assert.True(request.NeedsCallbackId);
        Assert.False(request.ExpectsCallback);
        Assert.True(Assert.IsType<SetLearnModeResponse>(request.ParseResponse(Response(FunctionType.SetLearnMode, "01"), Short)).IsOk);
        Assert.False(Assert.IsType<SetLearnModeResponse>(request.ParseResponse(Response(FunctionType.SetLearnMode, "00"), Short)).IsOk);
    }

    // ── Failed nodes ────────────────────────────────────────────────────────────

    [Fact]
    public void RemoveFailedNode_response_flags_and_status()
    {
        var request = new RemoveFailedNodeRequest(9) { CallbackId = 4 };
        Assert.Equal("0904", PayloadOf(request));
        Assert.Equal("000904", PayloadOf(request, Long));

        Assert.True(Assert.IsType<RemoveFailedNodeResponse>(request.ParseResponse(Response(FunctionType.RemoveFailedNode, "00"), Short)).IsOk);
        var busy = Assert.IsType<RemoveFailedNodeResponse>(request.ParseResponse(Response(FunctionType.RemoveFailedNode, "18"), Short));
        Assert.False(busy.IsOk);
        Assert.Equal(RemoveFailedNodeStartFlags.NodeNotFound | RemoveFailedNodeStartFlags.RemoveProcessBusy, busy.StartFlags);

        var removed = Assert.IsType<RemoveFailedNodeStatusReport>(request.ParseCallback(Request(FunctionType.RemoveFailedNode, "0401"), Short));
        Assert.True(removed.IsOk);
        Assert.False(Unsolicited<RemoveFailedNodeStatusReport>(Request(FunctionType.RemoveFailedNode, "0400")).IsOk);
    }

    [Fact]
    public void ReplaceFailedNode_awaits_only_the_response()
    {
        var request = new ReplaceFailedNodeRequest(9) { CallbackId = 5 };
        Assert.Equal("0905", PayloadOf(request));
        Assert.True(request.NeedsCallbackId);
        Assert.False(request.ExpectsCallback);
        Assert.True(Assert.IsType<ReplaceFailedNodeResponse>(request.ParseResponse(Response(FunctionType.ReplaceFailedNode, "00"), Short)).IsOk);

        var ready = Unsolicited<ReplaceFailedNodeStatusReport>(Request(FunctionType.ReplaceFailedNode, "0503"));
        Assert.Equal(ReplaceFailedNodeStatus.FailedNodeReplace, ready.Status);
        Assert.False(ready.IsOk);
        Assert.True(Unsolicited<ReplaceFailedNodeStatusReport>(Request(FunctionType.ReplaceFailedNode, "0504")).IsOk);
    }

    [Fact]
    public void IsFailedNode_is_reused_from_node_queries()
    {
        var request = new IsFailedNodeRequest(9);
        Assert.Equal("09", PayloadOf(request));
        Assert.True(Assert.IsType<IsFailedNodeResponse>(request.ParseResponse(Response(FunctionType.IsFailedNode, "01"), Short)).IsFailed);
    }

    // ── Routes ──────────────────────────────────────────────────────────────────

    [Fact]
    public void NeighborUpdate_is_multi_stage()
    {
        var request = new RequestNodeNeighborUpdateRequest(5, TimeSpan.FromSeconds(80)) { CallbackId = 6 };
        Assert.Equal("0506", PayloadOf(request));
        Assert.Equal(TimeSpan.FromSeconds(80), request.CallbackTimeout);

        var started = Assert.IsType<NodeNeighborUpdateReport>(request.ParseCallback(Request(FunctionType.RequestNodeNeighborUpdate, "0621"), Short));
        Assert.True(started.IsOk);
        Assert.False(started.IsFinal);
        var done = Assert.IsType<NodeNeighborUpdateReport>(request.ParseCallback(Request(FunctionType.RequestNodeNeighborUpdate, "0622"), Short));
        Assert.True(done.IsFinal);
        Assert.False(Assert.IsType<NodeNeighborUpdateReport>(request.ParseCallback(Request(FunctionType.RequestNodeNeighborUpdate, "0623"), Short)).IsOk);
    }

    [Fact]
    public async Task NeighborUpdate_waits_through_the_stages_on_the_host()
    {
        await using var fake = new FakeController
        {
            OnRequest = (msg, c) =>
            {
                var callbackId = msg.Payload.Span[1];
                c.SendRequest(FunctionType.RequestNodeNeighborUpdate, callbackId, 0x21);
                c.SendRequest(FunctionType.RequestNodeNeighborUpdate, callbackId, 0x22);
                return Task.CompletedTask;
            },
        };
        await using var host = new SerialApiHost(fake);
        (await host.StartAsync()).ThrowIfFailure();

        var report = (await host.SendAsync(new RequestNodeNeighborUpdateRequest(5, TimeSpan.FromSeconds(5)))).ValueOrThrow();

        Assert.Equal(NodeNeighborUpdateStatus.UpdateDone, report.Status);
    }

    [Fact]
    public void GetRoutingInfo_encodes_options_and_parses_the_node_mask()
    {
        Assert.Equal("050000", PayloadOf(new GetRoutingInfoRequest(5)));
        Assert.Equal("05C000", PayloadOf(new GetRoutingInfoRequest(5, removeNonRepeaters: true, removeBadLinks: true)));
        Assert.Equal("00058000", PayloadOf(new GetRoutingInfoRequest(5, removeBadLinks: true), Long));

        var request = new GetRoutingInfoRequest(5);
        var mask = "0D" + new string('0', 54) + "80"; // nodes 1, 3, 4 and 232
        var r = Assert.IsType<GetRoutingInfoResponse>(request.ParseResponse(Response(FunctionType.GetRoutingInfo, mask), Short));
        Assert.Equal([1, 3, 4, 232], r.NodeIds);
        Assert.Empty(Assert.IsType<GetRoutingInfoResponse>(request.ParseResponse(Response(FunctionType.GetRoutingInfo, "0D"), Short)).NodeIds);
    }

    [Fact]
    public void ReturnRoutes_encode_and_treat_only_NoAck_as_failure()
    {
        var assign = new AssignReturnRouteRequest(5, 1) { CallbackId = 7 };
        Assert.Equal("050107", PayloadOf(assign));
        Assert.Equal("000500" + "0107", PayloadOf(assign, Long));
        Assert.Throws<ArgumentException>(() => new AssignReturnRouteRequest(5, 5));
        Assert.True(Assert.IsType<WasSentResponse>(assign.ParseResponse(Response(FunctionType.AssignReturnRoute, "01"), Short)).IsOk);

        var ok = Assert.IsType<RouteTransmitReport>(assign.ParseCallback(Request(FunctionType.AssignReturnRoute, "0700"), Short));
        Assert.True(ok.IsOk);
        Assert.False(Assert.IsType<RouteTransmitReport>(assign.ParseCallback(Request(FunctionType.AssignReturnRoute, "0701"), Short)).IsOk);
        // zwave-js: other failures mean the node could not be reached; that is not reported as failure.
        Assert.True(Assert.IsType<RouteTransmitReport>(assign.ParseCallback(Request(FunctionType.AssignReturnRoute, "0702"), Short)).IsOk);

        Assert.Equal("0508", PayloadOf(new DeleteReturnRouteRequest(5) { CallbackId = 8 }));
        Assert.Equal("0509", PayloadOf(new AssignSucReturnRouteRequest(5) { CallbackId = 9 }));
        Assert.Equal("050A", PayloadOf(new DeleteSucReturnRouteRequest(5) { CallbackId = 10 }));
        Assert.Equal(TransmitStatus.Fail, Unsolicited<RouteTransmitReport>(Request(FunctionType.DeleteSucReturnRoute, "0A02")).TransmitStatus);
    }

    [Fact]
    public void SucReturnRoute_function_check_can_be_relaxed()
    {
        var strict = new AssignSucReturnRouteRequest(5) { CallbackId = 9 };
        Assert.True(strict.IsExpectedCallback(Request(FunctionType.AssignSucReturnRoute, "0900")));
        Assert.False(strict.IsExpectedCallback(Request(FunctionType.DeleteSucReturnRoute, "0900")));

        var relaxed = new AssignSucReturnRouteRequest(5, disableCallbackFunctionTypeCheck: true) { CallbackId = 9 };
        Assert.True(relaxed.IsExpectedCallback(Request(FunctionType.DeleteSucReturnRoute, "0900")));
        Assert.False(relaxed.IsExpectedCallback(Request(FunctionType.DeleteSucReturnRoute, "0800")));
        Assert.False(relaxed.IsExpectedCallback(Request(FunctionType.ApplicationCommand, "0900")));
    }

    [Fact]
    public void PriorityReturnRoutes_pad_the_repeaters()
    {
        var assign = new AssignPriorityReturnRouteRequest(5, 1, [2, 3], ZWaveDataRate.Rate100k) { CallbackId = 0x0B };
        Assert.Equal("0501" + "02030000" + "03" + "0B", PayloadOf(assign));
        Assert.Equal([2, 3], assign.Repeaters);
        Assert.Equal(FunctionType.AssignPriorityReturnRoute, assign.Function);

        var suc = new AssignPrioritySucReturnRouteRequest(5, [], ZWaveDataRate.Rate40k) { CallbackId = 0x0C };
        Assert.Equal("05" + "00000000" + "02" + "0C", PayloadOf(suc));
        Assert.Equal((FunctionType)0x58, suc.Function);

        Assert.Throws<ArgumentException>(() => new AssignPriorityReturnRouteRequest(5, 1, [2, 3, 4, 6, 7], ZWaveDataRate.Rate9k6));
        Assert.Throws<ArgumentException>(() => new AssignPrioritySucReturnRouteRequest(5, [233], ZWaveDataRate.Rate9k6));
        Assert.Throws<ArgumentException>(() => new AssignPriorityReturnRouteRequest(5, 5, [], ZWaveDataRate.Rate9k6));
    }

    [Fact]
    public void SetPriorityRoute_sets_clears_and_reads_the_node_ID_in_the_response()
    {
        var set = new SetPriorityRouteRequest(5, [2], ZWaveDataRate.Rate40k);
        Assert.Equal("05" + "02000000" + "02", PayloadOf(set));
        Assert.Equal("05", PayloadOf(new SetPriorityRouteRequest(5)));
        Assert.Null(new SetPriorityRouteRequest(5).Repeaters);

        // The response starts with the node ID (missing from the Host API spec).
        var r = Assert.IsType<SetPriorityRouteResponse>(set.ParseResponse(Response(FunctionType.SetPriorityRoute, "0501"), Short));
        Assert.Equal(5, r.NodeId);
        Assert.True(r.IsOk);
        var lr = Assert.IsType<SetPriorityRouteResponse>(set.ParseResponse(Response(FunctionType.SetPriorityRoute, "010100"), Long));
        Assert.Equal(257, lr.NodeId);
        Assert.False(lr.IsOk);
    }

    [Fact]
    public void GetPriorityRoute_parses_route_or_none()
    {
        var request = new GetPriorityRouteRequest(5);
        Assert.Equal("05", PayloadOf(request));

        var route = Assert.IsType<GetPriorityRouteResponse>(request.ParseResponse(Response(FunctionType.GetPriorityRoute, "05" + "10" + "02030000" + "03"), Short));
        Assert.Equal(RouteKind.Application, route.RouteKind);
        Assert.Equal([2, 3], route.Repeaters);
        Assert.Equal(ZWaveDataRate.Rate100k, route.RouteSpeed);

        var none = Assert.IsType<GetPriorityRouteResponse>(request.ParseResponse(Response(FunctionType.GetPriorityRoute, "0005" + "00"), Long));
        Assert.Equal(5, none.DestinationNodeId);
        Assert.Equal(RouteKind.None, none.RouteKind);
        Assert.Null(none.Repeaters);
        Assert.Null(none.RouteSpeed);
    }

    // ── Controller roles ────────────────────────────────────────────────────────

    [Fact]
    public void SetSucNodeId_expects_a_callback_only_for_another_node()
    {
        var other = new SetSucNodeIdRequest(5, ownNodeId: 1, enableSuc: true, enableSis: true) { CallbackId = 0x0D };
        Assert.Equal("05" + "01" + "25" + "01" + "0D", PayloadOf(other));
        Assert.True(other.ExpectsCallback);
        var report = Assert.IsType<SetSucNodeIdStatusReport>(other.ParseCallback(Request(FunctionType.SetSucNodeId, "0D05"), Short));
        Assert.True(report.IsOk);
        Assert.False(Unsolicited<SetSucNodeIdStatusReport>(Request(FunctionType.SetSucNodeId, "0D06")).IsOk);

        var self = new SetSucNodeIdRequest(1, ownNodeId: 1, enableSuc: true, enableSis: false) { CallbackId = 0x0E };
        Assert.False(self.ExpectsCallback);
        Assert.True(self.NeedsCallbackId);
        Assert.Equal("0001" + "01" + "25" + "00" + "0E", PayloadOf(self, Long));
        Assert.True(Assert.IsType<SetSucNodeIdResponse>(self.ParseResponse(Response(FunctionType.SetSucNodeId, "01"), Short)).IsOk);
    }

    [Fact]
    public void HardReset_sends_only_the_callback_ID()
    {
        var request = new HardResetRequest { CallbackId = 0x0F };
        Assert.Equal("0F", PayloadOf(request));
        Assert.True(request.ExpectsCallback);
        Assert.False(request.ExpectsResponse);
        Assert.Equal(0x0F, Assert.IsType<HardResetCallback>(request.ParseCallback(Request(FunctionType.HardReset, "0F"), Short)).CallbackId);
        Assert.Equal(MessagePriority.Controller, request.Priority);
    }

    // ── SmartStart application updates ──────────────────────────────────────────

    [Fact]
    public void SmartStart_home_ID_updates_classic_and_Long_Range()
    {
        var classic = Unsolicited<ApplicationUpdateSmartStartHomeId>(
            Request(FunctionType.ApplicationUpdateRequest, "85" + "00" + "80" + "FA5B829A" + "05" + "041001" + "5E9F"));
        Assert.False(classic.IsLongRange);
        Assert.True(classic.ReceiveStatus.FromForeignHomeId);
        Assert.Equal("FA5B829A", Convert.ToHexString(classic.NwiHomeId));

        var lr = Unsolicited<ApplicationUpdateSmartStartHomeId>(
            Request(FunctionType.ApplicationUpdateRequest, "87" + "0000" + "00" + "FA5B829A" + "04" + "041001" + "9F"), Long);
        Assert.True(lr.IsLongRange);
        Assert.Equal([CommandClasses.Security2], lr.SupportedCommandClasses);
    }

    [Fact]
    public void SmartStart_included_node_info_parses_and_tolerates_missing_fields()
    {
        var full = Unsolicited<ApplicationUpdateSmartStartIncludedNodeInfo>(Request(FunctionType.ApplicationUpdateRequest, "86" + "07" + "00" + "FA5B829A"));
        Assert.Equal(7, full.RemoteNodeId);
        Assert.NotNull(full.ReceiveStatus);
        Assert.Equal("FA5B829A", Convert.ToHexString(full.NwiHomeId!));

        var bare = Unsolicited<ApplicationUpdateSmartStartIncludedNodeInfo>(Request(FunctionType.ApplicationUpdateRequest, "8607"));
        Assert.Null(bare.ReceiveStatus);
        Assert.Null(bare.NwiHomeId);
    }
}
