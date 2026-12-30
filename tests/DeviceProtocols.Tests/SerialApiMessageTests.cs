using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Transport;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>
/// Typed Serial API messages. Payloads marked "stick" were captured from a real 500-series controller
/// (Z-Wave.Me, SDK 6.82) with read-only queries; the home ID is replaced by a made-up one.
/// </summary>
public class SerialApiMessageTests
{
    private const uint FakeHomeId = 0xC0FFEE01;

    private static SerialMessage Response(FunctionType function, string hex) => new(MessageType.Response, function, Convert.FromHexString(hex));

    private static SerialMessage Request(FunctionType function, string hex) => new(MessageType.Request, function, Convert.FromHexString(hex));

    private static T ParseResponse<T>(SerialApiRequest request, string hex, SerialApiContext? context = null)
    {
        var message = Response(request.Function, hex);
        Assert.True(request.IsExpectedResponse(message));
        return Assert.IsType<T>(request.ParseResponse(message, context ?? new SerialApiContext()));
    }

    private static string PayloadOf(SerialApiRequest request, SerialApiContext? context = null) =>
        Convert.ToHexString(request.ToMessage(context ?? new SerialApiContext()).Payload.Span);

    // ── Capability (stick payloads) ─────────────────────────────────────────────

    [Fact]
    public void GetControllerVersion_stick()
    {
        var r = ParseResponse<GetControllerVersionResponse>(new GetControllerVersionRequest(), "5A2D5761766520362E30390001");
        Assert.Equal("Z-Wave 6.09", r.LibraryVersion);
        Assert.Equal(ZWaveLibraryType.StaticController, r.LibraryType);
    }

    [Fact]
    public void GetControllerId_reads_home_and_node_ID_in_the_current_width()
    {
        var r = ParseResponse<GetControllerIdResponse>(new GetControllerIdRequest(), "C0FFEE0101");
        Assert.Equal(FakeHomeId, r.HomeId);
        Assert.Equal(1, r.OwnNodeId);

        var lr = ParseResponse<GetControllerIdResponse>(new GetControllerIdRequest(), "C0FFEE010001",
            new SerialApiContext { NodeIdType = NodeIdType.Long });
        Assert.Equal(1, lr.OwnNodeId);
    }

    [Fact]
    public void GetSerialApiCapabilities_stick()
    {
        var r = ParseResponse<GetSerialApiCapabilitiesResponse>(new GetSerialApiCapabilitiesRequest(),
            "0527011504000001FE877F88CF3FC047FBDFFDE067008080008086000000E87300800F000060DA00");
        Assert.Equal("5.39", r.FirmwareVersion);
        Assert.Equal(0x0115, r.ManufacturerId);
        Assert.Equal(0x0400, r.ProductType);
        Assert.Equal(0x0001, r.ProductId);
        Assert.Equal(94, r.SupportedFunctions.Count);
        Assert.Contains(FunctionType.SendData, r.SupportedFunctions);
        Assert.Contains(FunctionType.SerialApiSetup, r.SupportedFunctions);
        Assert.Contains(FunctionType.GetProtocolVersion, r.SupportedFunctions);
        Assert.DoesNotContain(FunctionType.GetLongRangeNodes, r.SupportedFunctions);
    }

    [Fact]
    public void GetControllerCapabilities_stick()
    {
        var r = ParseResponse<GetControllerCapabilitiesResponse>(new GetControllerCapabilitiesRequest(), "1C");
        Assert.False(r.IsSecondary);
        Assert.True(r.IsSisPresent);
        Assert.True(r.WasRealPrimary);
        Assert.True(r.IsStaticUpdateController);
        Assert.False(r.NoNodesIncluded);
    }

    [Fact]
    public void GetSerialApiInitData_stick()
    {
        var r = ParseResponse<GetSerialApiInitDataResponse>(new GetSerialApiInitDataRequest(),
            "06081D791D0000000000000000000000000000000000000000000000000000000500");
        Assert.Equal(6, r.ApiVersion);
        Assert.False(r.IsOfficialApiVersion);
        Assert.Equal(NodeType.Controller, r.NodeType);
        Assert.True(r.IsPrimary);
        Assert.True(r.IsSis);
        Assert.Equal([1, 4, 5, 6, 7, 9, 11, 12, 13], r.NodeIds);
        Assert.Equal("ZW050x", r.ChipName);
    }

    [Fact]
    public void GetSerialApiInitData_ignores_a_node_mask_of_the_wrong_length()
    {
        var r = ParseResponse<GetSerialApiInitDataResponse>(new GetSerialApiInitDataRequest(), "0A0002FFFF");
        Assert.Equal(1, r.ApiVersion);
        Assert.True(r.IsOfficialApiVersion);
        Assert.Empty(r.NodeIds);
        Assert.Null(r.ChipName);
    }

    [Fact]
    public void GetProtocolVersion_stick_and_SDK()
    {
        var r = ParseResponse<GetProtocolVersionResponse>(new GetProtocolVersionRequest(), "000609000069");
        Assert.Equal("6.9.0", r.ProtocolVersion);
        Assert.Equal((ushort)0x0069, r.ApplicationFrameworkBuild);
        Assert.Null(r.GitCommitHash);
        Assert.Equal(new Version(6, 82, 1), ZWaveSdkVersions.ToSdkVersion(r.ProtocolVersion));
    }

    [Fact]
    public void GetSucNodeId_stick() =>
        Assert.Equal(1, ParseResponse<GetSucNodeIdResponse>(new GetSucNodeIdRequest(), "01").SucNodeId);

    [Fact]
    public void GetLongRangeNodes_maps_the_segment_and_drops_IDs_past_4000()
    {
        var request = new GetLongRangeNodesRequest(0);
        Assert.Equal("00", PayloadOf(request));
        var r = ParseResponse<GetLongRangeNodesResponse>(request, "0100040100008000");
        Assert.True(r.MoreNodes);
        Assert.Equal([256, 287], r.NodeIds);

        // Segment 29 starts at 256 + 29 × 128 = 3968; bit 40 would be node 4008.
        var last = ParseResponse<GetLongRangeNodesResponse>(new GetLongRangeNodesRequest(29), "001D0601000000000001");
        Assert.Equal([3968], last.NodeIds);
    }

    // ── SerialApiSetup ──────────────────────────────────────────────────────────

    [Fact]
    public void SerialApiSetup_GetSupportedCommands_single_byte_flags()
    {
        var request = new SerialApiSetupGetSupportedCommandsRequest();
        Assert.Equal("01", PayloadOf(request));
        var r = ParseResponse<SerialApiSetupGetSupportedCommandsResponse>(request, "0122");
        Assert.Equal(
            new HashSet<SerialApiSetupCommand> { SerialApiSetupCommand.GetSupportedCommands, SerialApiSetupCommand.SetTxStatusReport, SerialApiSetupCommand.GetRFRegion },
            r.SupportedCommands);
    }

    [Theory]
    [InlineData("7.19.0", SerialApiSetupCommand.SetTxStatusReport)] // shifted by one: bit 2 is command 2
    [InlineData("7.19.1", SerialApiSetupCommand.SetLongRangeMaximumTxPower)] // bit 2 is command 3
    public void SerialApiSetup_GetSupportedCommands_bitmask_depends_on_SDK(string sdk, SerialApiSetupCommand expected)
    {
        var context = new SerialApiContext { SdkVersion = Version.Parse(sdk) };
        var r = ParseResponse<SerialApiSetupGetSupportedCommandsResponse>(new SerialApiSetupGetSupportedCommandsRequest(), "01FF04", context);
        Assert.Equal(new HashSet<SerialApiSetupCommand> { SerialApiSetupCommand.GetSupportedCommands, expected }, r.SupportedCommands);
    }

    [Fact]
    public void SerialApiSetup_unsupported_answer_matches_and_fails()
    {
        var request = new SerialApiSetupGetRFRegionRequest();
        Assert.False(request.IsExpectedResponse(Response(FunctionType.SerialApiSetup, "1002")));
        var r = ParseResponse<SerialApiSetupUnsupportedResponse>(request, "0020");
        Assert.False(r.IsOk);
        Assert.Equal(SerialApiSetupCommand.GetRFRegion, r.Command);
    }

    [Fact]
    public void SerialApiSetup_gets_and_sets()
    {
        Assert.Equal(RFRegion.Europe, ParseResponse<SerialApiSetupGetRFRegionResponse>(new SerialApiSetupGetRFRegionRequest(), "2000").Region);
        Assert.Equal(46, ParseResponse<SerialApiSetupGetMaximumPayloadSizeResponse>(new SerialApiSetupGetMaximumPayloadSizeRequest(), "102E").MaxPayloadSize);
        Assert.Equal("11", PayloadOf(new SerialApiSetupGetMaximumPayloadSizeRequest(longRange: true)));
        Assert.Equal("8002", PayloadOf(new SerialApiSetupSetNodeIdTypeRequest(NodeIdType.Long)));
        Assert.Equal("02FF", PayloadOf(new SerialApiSetupSetTxStatusReportRequest(true)));
        Assert.True(ParseResponse<SerialApiSetupSuccessResponse>(new SerialApiSetupSetNodeIdTypeRequest(NodeIdType.Long), "8001").IsOk);
    }

    // ── Controller setup ────────────────────────────────────────────────────────

    [Fact]
    public void Controller_setters_encode()
    {
        Assert.Equal("", PayloadOf(new SoftResetRequest()));
        var timeouts = new SetSerialApiTimeoutsRequest(TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(150));
        Assert.Equal("640F", PayloadOf(timeouts));
        var old = ParseResponse<SetSerialApiTimeoutsResponse>(timeouts, "0A0F");
        Assert.Equal(TimeSpan.FromMilliseconds(100), old.OldAckTimeout);
        Assert.Equal("010207025E86",
            PayloadOf(new SetApplicationNodeInformationRequest(true, 0x02, 0x07, [CommandClasses.ZWavePlusInfo, CommandClasses.Version])));
    }

    // ── Node queries ────────────────────────────────────────────────────────────

    [Fact]
    public void GetNodeProtocolInfo_encodes_node_ID_and_parses_info()
    {
        var request = new GetNodeProtocolInfoRequest(5);
        Assert.Equal("05", PayloadOf(request));
        Assert.Equal("0005", PayloadOf(request, new SerialApiContext { NodeIdType = NodeIdType.Long }));
        var r = ParseResponse<GetNodeProtocolInfoResponse>(request, "D39C01041001");
        Assert.True(r.Protocol.IsListening);
        Assert.True(r.Protocol.IsRouting);
        Assert.Equal(new DeviceClass(0x04, 0x10, 0x01), r.DeviceClass);
    }

    [Fact]
    public void RequestNodeInfo_matches_only_its_node()
    {
        var request = new RequestNodeInfoRequest(5);
        Assert.False(request.NeedsCallbackId);
        Assert.Equal("05", PayloadOf(request));
        Assert.True(ParseResponse<WasSentResponse>(request, "01").IsOk);

        Assert.True(request.IsExpectedCallback(Request(FunctionType.ApplicationUpdateRequest, "8405050410015E86")));
        Assert.False(request.IsExpectedCallback(Request(FunctionType.ApplicationUpdateRequest, "8406050410015E86")));
        Assert.True(request.IsExpectedCallback(Request(FunctionType.ApplicationUpdateRequest, "810000")));

        var update = Assert.IsType<ApplicationUpdateNodeInfo>(
            request.ParseCallback(Request(FunctionType.ApplicationUpdateRequest, "8405050410015E86"), new SerialApiContext()));
        Assert.Equal(5, update.Node.NodeId);
        Assert.Equal([CommandClasses.ZWavePlusInfo, CommandClasses.Version], update.Node.CommandClasses.Supported);
    }

    // ── Transport ───────────────────────────────────────────────────────────────

    [Fact]
    public void SendData_encodes_and_parses_the_TX_report()
    {
        var request = new SendDataRequest(5, new byte[] { 0x25, 0x01, 0xFF });
        request.CallbackId = 0x12;
        Assert.Equal("05032501FF2512", PayloadOf(request));
        Assert.Equal("00050325" + "01FF2512", PayloadOf(request, new SerialApiContext { NodeIdType = NodeIdType.Long }));
        Assert.True(request.IsExpectedResponse(Response(FunctionType.SendData, "01")));
        Assert.True(ParseResponse<SendDataResponse>(request, "01").IsOk);

        var callback = Request(FunctionType.SendData, "1200" + "0003" + "00" + "7F" + "7F7F7F7F" + "00" + "00" + "01" + "00000000" + "01" + "01");
        Assert.True(request.IsExpectedCallback(callback));
        var report = Assert.IsType<SendDataTransmitReport>(request.ParseCallback(callback, new SerialApiContext()));
        Assert.True(report.IsOk);
        Assert.Equal((ushort)3, report.TxReport?.TxTicks);
    }

    [Fact]
    public void SendData_bridge_and_multicast_encode()
    {
        var cc = new byte[] { 0x20, 0x01, 0x00 };
        var bridge = new SendDataBridgeRequest(1, 5, cc);
        bridge.CallbackId = 7;
        Assert.Equal("010503200100" + "25" + "00000000" + "07", PayloadOf(bridge));

        var multicast = new SendDataMulticastRequest([2, 3], cc);
        multicast.CallbackId = 8;
        Assert.Equal("020203" + "03200100" + "2508", PayloadOf(multicast));

        var multicastBridge = new SendDataMulticastBridgeRequest(1, [2, 3], cc);
        multicastBridge.CallbackId = 9;
        Assert.Equal("01020203" + "03200100" + "2509", PayloadOf(multicastBridge));

        var failed = Assert.IsType<SendDataTransmitReport>(multicast.ParseCallback(Request(FunctionType.SendDataMulticast, "0801"), new SerialApiContext()));
        Assert.Equal(TransmitStatus.NoAck, failed.TransmitStatus);
        Assert.Null(failed.TxReport);
    }

    // ── Unsolicited ─────────────────────────────────────────────────────────────

    [Fact]
    public void ApplicationCommand_parses()
    {
        var message = Request(FunctionType.ApplicationCommand, "0005032503FF");
        var r = Assert.IsType<ApplicationCommandRequest>(MessageRegistry.ParseUnsolicited(message, new SerialApiContext()).ValueOrThrow());
        Assert.Equal(5, r.SourceNodeId);
        Assert.Equal(FrameType.Singlecast, r.Status.FrameType);
        Assert.Equal("2503FF", Convert.ToHexString(r.CommandBytes.Span));
    }

    [Fact]
    public void BridgeApplicationCommand_parses_multicast_mask_and_RSSI()
    {
        var message = Request(FunctionType.BridgeApplicationCommand, "08" + "01" + "05" + "03" + "200100" + "01" + "0C" + "C8");
        var r = Assert.IsType<BridgeApplicationCommandRequest>(MessageRegistry.ParseUnsolicited(message, new SerialApiContext()).ValueOrThrow());
        Assert.Equal(FrameType.Multicast, r.Status.FrameType);
        Assert.Equal(1, r.DestinationNodeId);
        Assert.Equal(5, r.SourceNodeId);
        Assert.Equal([3, 4], r.MulticastNodeIds);
        Assert.Equal((sbyte)-56, r.Rssi);
    }

    [Fact]
    public void ReceiveStatus_explore_only_counts_for_broadcast()
    {
        Assert.True(ReceiveStatus.Parse(0x14).IsExploreFrame);
        Assert.False(ReceiveStatus.Parse(0x10).IsExploreFrame);
        Assert.True(ReceiveStatus.Parse(0x01).RoutedBusy);
    }

    [Fact]
    public void ApplicationUpdate_types()
    {
        var ctx = new SerialApiContext();
        Assert.IsType<ApplicationUpdateNodeInfoRequestFailed>(MessageRegistry.ParseUnsolicited(Request(FunctionType.ApplicationUpdateRequest, "810000"), ctx).ValueOrThrow());
        var removed = Assert.IsType<ApplicationUpdateNodeId>(MessageRegistry.ParseUnsolicited(Request(FunctionType.ApplicationUpdateRequest, "2007"), ctx).ValueOrThrow());
        Assert.Equal(ApplicationUpdateType.NodeRemoved, removed.UpdateType);
        Assert.Equal(7, removed.NodeId);

        var smartStart = Assert.IsType<ApplicationUpdateSmartStartHomeId>(MessageRegistry.ParseUnsolicited(
            Request(FunctionType.ApplicationUpdateRequest, "85" + "00" + "00" + "D1E2F304" + "02" + "041001" + "5E9F"), ctx).ValueOrThrow());
        Assert.Equal("D1E2F304", Convert.ToHexString(smartStart.NwiHomeId));
        Assert.Equal([CommandClasses.ZWavePlusInfo, CommandClasses.Security2], smartStart.SupportedCommandClasses);

        Assert.IsType<ApplicationUpdateOther>(MessageRegistry.ParseUnsolicited(Request(FunctionType.ApplicationUpdateRequest, "80"), ctx).ValueOrThrow());
        Assert.True(MessageRegistry.ParseUnsolicited(Request(FunctionType.ApplicationUpdateRequest, "84"), ctx).IsFailure);
    }

    [Fact]
    public void SerialApiStarted_parses()
    {
        var r = Assert.IsType<SerialApiStartedRequest>(MessageRegistry.ParseUnsolicited(
            Request(FunctionType.SerialApiStarted, "07" + "00" + "01" + "02" + "07" + "02" + "5E9F" + "01"), new SerialApiContext()).ValueOrThrow());
        Assert.Equal(SerialApiWakeUpReason.SoftwareReset, r.WakeUpReason);
        Assert.True(r.IsListening);
        Assert.True(r.SupportsLongRange);
        Assert.Equal([CommandClasses.ZWavePlusInfo, CommandClasses.Security2], r.CommandClasses.Supported);
    }

    [Fact]
    public void Unknown_requests_stay_raw() =>
        Assert.IsType<RawSerialApiMessage>(MessageRegistry.ParseUnsolicited(Request(FunctionType.GetControllerId, "00"), new SerialApiContext()).ValueOrThrow());

    // ── Identify against the fake controller ───────────────────────────────────

    [Fact]
    public async Task ControllerIdentity_runs_the_read_only_queries_and_fills_the_context()
    {
        var replies = new Dictionary<FunctionType, string>
        {
            [FunctionType.GetSerialApiCapabilities] = "0527011504000001FE877F88CF3FC047FBDFFDE067008080008086000000E87300800F000060DA00",
            [FunctionType.GetControllerVersion] = "5A2D5761766520362E30390001",
            [FunctionType.GetProtocolVersion] = "000609000069",
            [FunctionType.GetControllerId] = "C0FFEE0101",
            [FunctionType.GetControllerCapabilities] = "1C",
            [FunctionType.GetSerialApiInitData] = "06081D791D0000000000000000000000000000000000000000000000000000000500",
            [FunctionType.GetSucNodeId] = "01",
        };
        await using var fake = new FakeController
        {
            OnRequest = (msg, c) =>
            {
                if (msg.Function == FunctionType.SerialApiSetup)
                {
                    // Supported: GetSupportedCommands + GetRFRegion. Region Europe.
                    c.SendResponse(msg.Function, msg.Payload.Span[0] == 0x01 ? [0x01, 0x21] : [0x20, 0x00]);
                }
                else
                {
                    c.SendResponse(msg.Function, Convert.FromHexString(replies[msg.Function]));
                }
                return Task.CompletedTask;
            },
        };
        await using var host = new SerialApiHost(fake);
        (await host.StartAsync()).ThrowIfFailure();

        var identity = (await ControllerIdentity.QueryAsync(host)).ValueOrThrow();

        Assert.Equal(new Version(6, 82, 1), identity.SdkVersion);
        Assert.Equal(FakeHomeId, identity.HomeId);
        Assert.Equal(1, identity.OwnNodeId);
        Assert.Equal(RFRegion.Europe, identity.RfRegion);
        Assert.Null(identity.MaxPayloadSize);
        Assert.Equal([1, 4, 5, 6, 7, 9, 11, 12, 13], identity.AllNodeIds);
        Assert.Equal(FakeHomeId, host.Context.HomeId);
        Assert.Equal(new Version(6, 82, 1), host.Context.SdkVersion);

        // Only queries went out: no setters, nothing addressed to a node.
        FunctionType[] readOnly = [.. replies.Keys, FunctionType.SerialApiSetup];
        Assert.All(fake.Requests, r => Assert.Contains(r.Function, readOnly));
        Assert.All(fake.Requests.Where(r => r.Function == FunctionType.SerialApiSetup),
            r => Assert.Contains(r.Payload.Span[0], new byte[] { 0x01, 0x20 }));
    }

    [Fact]
    public async Task Unsupported_functions_are_refused_before_sending()
    {
        await using var fake = new FakeController();
        await using var host = new SerialApiHost(fake);
        (await host.StartAsync()).ThrowIfFailure();
        host.Context.SupportedFunctions = new HashSet<FunctionType> { FunctionType.GetControllerVersion };

        var result = await host.SendAsync(new GetLongRangeNodesRequest(0));

        Assert.Equal(DeviceProtocolsErrors.NotSupported, result.Error?.Code);
        Assert.Empty(fake.Requests);
    }
}
