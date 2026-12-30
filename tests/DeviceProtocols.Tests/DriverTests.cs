using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

public class DriverTests
{
    private static readonly byte[] Key = Convert.FromHexString("0102030405060708090A0B0C0D0E0F10");
    private static readonly byte[] S0Key = Convert.FromHexString("A0A1A2A3A4A5A6A7A8A9AAABACADAEAF");

    private static readonly ZWaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(300),
        Response = TimeSpan.FromMilliseconds(500),
        SendDataCallback = TimeSpan.FromMilliseconds(1000),
        SendDataAbort = TimeSpan.FromMilliseconds(800),
    };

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
    }

    private static async Task<Rig> StartAsync(bool keys = false)
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        var options = new ZWaveDriverOptions
        {
            ReportTimeout = TimeSpan.FromMilliseconds(500),
            NonceTimeout = TimeSpan.FromMilliseconds(500),
            NetworkKeys = keys
                ? new Dictionary<SecurityClass, byte[]> { [SecurityClass.S2Unauthenticated] = Key, [SecurityClass.S0Legacy] = S0Key }
                : new Dictionary<SecurityClass, byte[]>(),
        };
        var driver = new ZWaveDriver(host, options);
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        return new Rig { Fake = fake, Network = network, Host = host, Driver = driver };
    }

    private static Dictionary<SecurityClass, byte[]> NodeKeys => new() { [SecurityClass.S2Unauthenticated] = Key, [SecurityClass.S0Legacy] = S0Key };

    [Fact]
    public async Task Get_returns_the_report()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(2) { Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(true)] : [] });

        var report = (await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 2 })).ValueOrThrow();

        Assert.True(report.CurrentValue);
        Assert.IsType<BinarySwitchGet>(Assert.Single(node.Received));
    }

    [Fact]
    public async Task Set_without_report_returns_after_delivery()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(2));
        var r = await rig.Driver.SendCommandAsync(new BinarySwitchSet(true) { NodeId = 2 });
        Assert.True(r.IsSuccess);
        Assert.Null(r.Value);
        Assert.IsType<BinarySwitchSet>(Assert.Single(node.Received));
    }

    [Fact]
    public async Task A_command_too_large_for_the_controller_is_refused_as_a_result()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(2));
        var big = new UnknownCommand(new CcFrame(CommandClasses.Basic, 0x01, new byte[60], 2, 0, FrameType.Singlecast)) { NodeId = 2 };
        var r = await rig.Driver.SendCommandAsync(big);
        Assert.Equal(ZWaveErrors.PayloadTooLong, r.Error!.Code);
        Assert.Empty(node.Received);
    }

    [Fact]
    public async Task A_value_the_command_cannot_encode_is_refused_as_a_result()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new MockNode(2));
        var r = await rig.Driver.SendCommandAsync(new ThermostatSetpointSet(1, 1000.0 / 3, 0, precision: 7) { NodeId = 2 });
        Assert.Equal(DeviceProtocolsErrors.Invalid, r.Error!.Code);
    }

    [Fact]
    public async Task Missing_report_times_out()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new MockNode(2));
        var r = await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 2 });
        Assert.Equal(DeviceProtocolsErrors.Timeout, r.Error!.Code);
    }

    [Fact]
    public async Task No_ack_is_retried_and_marks_a_listening_node_dead()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(2) { Acks = false });
        var r = await rig.Driver.SendCommandAsync(new BinarySwitchSet(true) { NodeId = 2 }, new SendCommandOptions { MaxSendAttempts = 2 });
        Assert.Equal(DeviceProtocolsErrors.Unreachable, r.Error!.Code);
        Assert.Equal(2, rig.Fake.Requests.Count(m => m.Function == CL.DeviceProtocols.Protocols.ZWave.Serial.FunctionType.SendData));
        Assert.Equal(NodeStatus.Dead, rig.Driver.Nodes[2].Status);
        Assert.Empty(node.Received);
    }

    [Fact]
    public async Task Endpoint_commands_use_multi_channel_both_ways()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(2) { Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(false)] : [] });

        var report = (await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 2, EndpointIndex = 3 })).ValueOrThrow();

        Assert.Equal(3, report.EndpointIndex);
        Assert.Equal(0x60, node.Frames[0][0]);
    }

    [Fact]
    public async Task Supervised_set_returns_the_supervision_report()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(2));
        rig.Driver.GetOrAddNode(2).SetCc(CommandClasses.Supervision, new CcSupport(true, Version: 2));

        var r = (await rig.Driver.SendCommandAsync(new BinarySwitchSet(true) { NodeId = 2 }, new SendCommandOptions { UseSupervision = true })).ValueOrThrow();

        Assert.Equal(SupervisionStatus.Success, Assert.IsType<SupervisionReport>(r).Status);
        Assert.IsType<BinarySwitchSet>(Assert.Single(node.Received));
        Assert.Equal(0x6C, node.Frames[0][0]);
    }

    [Fact]
    public async Task Received_report_raises_the_event()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new MockNode(5));
        var received = new TaskCompletionSource<ReceivedCommand>();
        rig.Driver.CommandReceived += r => received.TrySetResult(r);

        rig.Network.SendToController(5, [0x25, 0x03, 0xFF]);

        var got = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(5, got.NodeId);
        Assert.True(Assert.IsType<BinarySwitchReport>(got.Command).CurrentValue);
    }

    [Fact]
    public async Task Supervised_command_from_a_node_is_answered()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        var received = new TaskCompletionSource<ReceivedCommand>();
        rig.Driver.CommandReceived += r => received.TrySetResult(r);

        // Supervision Get (session 7) carrying a Binary Switch Set.
        rig.Network.SendToController(5, [0x6C, 0x01, 0x07, 0x03, 0x25, 0x01, 0xFF]);

        Assert.IsType<BinarySwitchSet>((await received.Task.WaitAsync(TimeSpan.FromSeconds(2))).Command);
        await WaitUntilAsync(() => node.Received.OfType<SupervisionReport>().Any());
        var report = node.Received.OfType<SupervisionReport>().Single();
        Assert.Equal(7, report.SessionId);
        Assert.Equal(SupervisionStatus.Success, report.Status);
    }

    [Fact]
    public async Task S2_get_runs_the_nonce_exchange_and_decrypts_the_report()
    {
        await using var rig = await StartAsync(keys: true);
        var node = rig.Network.Add(new MockNode(2, NodeKeys, SecurityClass.S2Unauthenticated)
        {
            Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(true)] : [],
        });
        rig.Driver.GetOrAddNode(2).SetSecurityClass(SecurityClass.S2Unauthenticated, true);

        var report = (await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 2 })).ValueOrThrow();

        Assert.True(report.CurrentValue);
        Assert.Equal(SecurityClass.S2Unauthenticated, report.SecurityClass);
        Assert.Equal(0x9F, node.Frames[0][0]); // Nonce Get first
        Assert.Equal(0x01, node.Frames[0][1]);

        // Second command uses the established SPAN: one frame only.
        var before = node.Frames.Count;
        (await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 2 })).ValueOrThrow();
        Assert.Equal(before + 1, node.Frames.Count);
    }

    [Fact]
    public async Task A_node_with_S2_is_asked_with_encryption_even_for_what_it_also_supports_without()
    {
        await using var rig = await StartAsync(keys: true);
        var mock = rig.Network.Add(new MockNode(2, NodeKeys, SecurityClass.S2Unauthenticated) { Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(true)] : [] });
        var node = rig.Driver.GetOrAddNode(2);
        node.SetSecurityClass(SecurityClass.S2Unauthenticated, true);
        node.SetCc(CommandClasses.BinarySwitch, new CcSupport(true, false, false, 1)); // listed in the NIF, not among the secure ones

        Assert.True((await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 2 })).ValueOrThrow().CurrentValue);
        Assert.All(mock.Frames, f => Assert.Equal(0x9F, f[0]));
    }

    [Fact]
    public async Task S2_resyncs_when_the_node_lost_the_span()
    {
        await using var rig = await StartAsync(keys: true);
        rig.Network.Add(new MockNode(2, NodeKeys, SecurityClass.S2Unauthenticated) { Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(true)] : [] });
        rig.Driver.GetOrAddNode(2).SetSecurityClass(SecurityClass.S2Unauthenticated, true);
        (await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 2 })).ValueOrThrow();

        // The node reboots: new node, same keys, no SPAN.
        var rebooted = rig.Network.Add(new MockNode(2, NodeKeys, SecurityClass.S2Unauthenticated) { Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(false)] : [] });
        // It starts at a random sequence number. When that is by chance its last one, the driver takes the frame for a repeated one.
        var last = (byte)(rig.Driver.Context.SecurityManager2!.GetNextPeerSequenceNumber(2)!.Value - 1);
        if ((byte)(rebooted.Context.SecurityManager2!.NextSequenceNumber(MockNetwork.ControllerId) + 1) == last)
            rebooted.Context.SecurityManager2.NextSequenceNumber(MockNetwork.ControllerId);

        var report = (await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 2 })).ValueOrThrow();

        Assert.False(report.CurrentValue);
        Assert.Equal(2, rebooted.Frames.Count); // undecryptable frame, then the resent one
    }

    [Fact]
    public async Task S2_frame_from_an_unsynced_node_gets_a_nonce_report()
    {
        await using var rig = await StartAsync(keys: true);
        var node = rig.Network.Add(new MockNode(2, NodeKeys, SecurityClass.S2Unauthenticated));
        rig.Driver.GetOrAddNode(2).SetSecurityClass(SecurityClass.S2Unauthenticated, true);

        // The node asks the driver for a nonce, as it would before sending an unsolicited report.
        node.Send(new Security2NonceGet());
        await WaitUntilAsync(() => node.Frames.Count > 0);
        Assert.Equal(new byte[] { 0x9F, 0x02 }, node.Frames[0][..2]);
    }

    [Fact]
    public async Task Unsolicited_s2_report_after_nonce_exchange_is_decrypted()
    {
        await using var rig = await StartAsync(keys: true);
        var node = rig.Network.Add(new MockNode(2, NodeKeys, SecurityClass.S2Unauthenticated));
        rig.Driver.GetOrAddNode(2).SetSecurityClass(SecurityClass.S2Unauthenticated, true);
        var received = new TaskCompletionSource<ReceivedCommand>();
        rig.Driver.CommandReceived += r => { if (r.Command is BinarySwitchReport) received.TrySetResult(r); };

        // Node gets the driver's nonce, then sends an encrypted report with a SPAN extension.
        node.Send(new Security2NonceGet());
        await WaitUntilAsync(() => node.Context.SecurityManager2!.GetSpanState(MockNetwork.ControllerId) == CL.DeviceProtocols.Protocols.ZWave.Security.SpanState.RemoteEi);
        node.Send(new Security2MessageEncapsulation(new BinarySwitchReport(true), SecurityClass.S2Unauthenticated));

        var got = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(SecurityClass.S2Unauthenticated, got.Command.SecurityClass);
    }

    [Fact]
    public async Task S0_get_runs_the_nonce_exchanges_both_ways()
    {
        await using var rig = await StartAsync(keys: true);
        var node = rig.Network.Add(new MockNode(3, NodeKeys, SecurityClass.S0Legacy) { Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(true)] : [] });
        rig.Driver.GetOrAddNode(3).SetSecurityClass(SecurityClass.S0Legacy, true);
        foreach (var c in SecurityClasses.Order.Where(c => c != SecurityClass.S0Legacy)) rig.Driver.GetOrAddNode(3).SetSecurityClass(c, false);

        var report = (await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 3 }, new SendCommandOptions { ReportTimeout = TimeSpan.FromSeconds(2) })).ValueOrThrow();

        Assert.True(report.CurrentValue);
        Assert.Equal(SecurityClass.S0Legacy, report.SecurityClass);
        Assert.Contains(node.Received, c => c is BinarySwitchGet);
    }

    [Fact]
    public async Task Transport_service_datagram_is_reassembled_and_acknowledged()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(4));
        var received = new TaskCompletionSource<ReceivedCommand>();
        rig.Driver.CommandReceived += r => received.TrySetResult(r);

        // A Configuration-style long frame: use Multi Command with many Basic Reports (60 bytes).
        var inner = Enumerable.Range(0, 15).Select(_ => (CommandClass)new BasicReport(10)).ToList();
        var big = new MultiCommandEncapsulation(inner) { NodeId = 1 };
        var bytes = big.Serialize(node.Context);
        foreach (var segment in TransportServiceCc.Segment(bytes, 2)) node.Send(segment);

        var got = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsType<BasicReport>(got.Command);
        await WaitUntilAsync(() => node.Received.OfType<TransportServiceSegmentComplete>().Any());
    }

    [Fact]
    public async Task Higher_priority_transactions_go_first()
    {
        var gate = new PriorityGate();
        var order = new List<string>();
        var first = await gate.AcquireAsync(MessagePriority.Normal);
        var poll = Task.Run(async () => { using (await gate.AcquireAsync(MessagePriority.Poll)) lock (order) order.Add("poll"); });
        await WaitUntilAsync(() => gate.Waiting == 1);
        var immediate = Task.Run(async () => { using (await gate.AcquireAsync(MessagePriority.Immediate)) lock (order) order.Add("immediate"); });
        await WaitUntilAsync(() => gate.Waiting == 2);
        first.Dispose();
        await Task.WhenAll(poll, immediate);
        Assert.Equal(["immediate", "poll"], order);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Condition not met in time.");
            await Task.Delay(10);
        }
    }
}
