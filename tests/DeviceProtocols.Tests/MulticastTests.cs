using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>Sending to several nodes at once (zwave-js virtual nodes).</summary>
public class MulticastTests
{
    private static readonly byte[] Key = Convert.FromHexString("0102030405060708090A0B0C0D0E0F10");
    private static readonly byte[] Key2 = Convert.FromHexString("1102030405060708090A0B0C0D0E0F10");
    private static readonly byte[] S0Key = Convert.FromHexString("A0A1A2A3A4A5A6A7A8A9AAABACADAEAF");
    private static Dictionary<SecurityClass, byte[]> Keys => new()
    {
        [SecurityClass.S2Unauthenticated] = Key, [SecurityClass.S2Authenticated] = Key2, [SecurityClass.S0Legacy] = S0Key,
    };
    private static readonly ValueId Switch = new(CommandClasses.BinarySwitch, 0, "targetValue");
    private static readonly ValueId Current = new(CommandClasses.BinarySwitch, 0, "currentValue");

    private sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required MockNetwork Network { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZWaveDriver Driver { get; init; }

        /// <summary>Adds a node on both sides.</summary>
        public MockNode Add(ushort id, SecurityClass security = SecurityClass.None, byte version = 2, bool supervision = false, params CommandClasses[] ccs)
        {
            var mock = Network.Add(security == SecurityClass.None ? new MockNode(id) : new MockNode(id, Keys, security));
            var node = Driver.GetOrAddNode(id);
            foreach (var c in SecurityClasses.Order) node.SetSecurityClass(c, c == security);
            foreach (var cc in ccs.Length > 0 ? ccs : [CommandClasses.BinarySwitch])
                node.SetCc(cc, new CcSupport(true, Secure: security != SecurityClass.None, Version: version));
            if (supervision) node.SetCc(CommandClasses.Supervision, new CcSupport(true, Version: 1));
            return mock;
        }

        public VirtualNode Group(params ushort[] ids) => Driver.GetMulticastGroup(ids).Value!;

        public async ValueTask DisposeAsync()
        {
            await Driver.DisposeAsync();
            await Host.DisposeAsync();
            await Fake.DisposeAsync();
        }
    }

    private static async Task<Rig> StartAsync()
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, new ZWaveTimeouts
        {
            Ack = TimeSpan.FromMilliseconds(300),
            Response = TimeSpan.FromMilliseconds(500),
            SendDataCallback = TimeSpan.FromSeconds(1),
            SendDataAbort = TimeSpan.FromMilliseconds(800),
        });
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZWaveDriver(host, new ZWaveDriverOptions
        {
            ReportTimeout = TimeSpan.FromSeconds(3),
            NonceTimeout = TimeSpan.FromSeconds(3),
            VerifyDelay = TimeSpan.FromMilliseconds(100),
            VerifyDelayFast = TimeSpan.FromMilliseconds(50),
            MaxSendAttempts = 1,
            NetworkKeys = Keys,
        });
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        return new Rig { Fake = fake, Network = network, Host = host, Driver = driver };
    }

    private static int Count<T>(RecordedList<CommandClass> list) where T : CommandClass
    {
        lock (list) return list.OfType<T>().Count();
    }

    // The nodes work through a frame while the driver already has its callback.
    private static async Task WaitForAsync(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++) await Task.Delay(10);
        Assert.True(done(), "Timed out.");
    }

    private static GroupSendStatus StatusOf(GroupSendResult r, ushort node) => r.Nodes.Single(n => n.NodeId == node).Status;

    [Fact]
    public async Task Plain_nodes_get_one_multicast_and_the_values_are_updated()
    {
        await using var rig = await StartAsync();
        var a = rig.Add(2);
        var b = rig.Add(3);

        var r = (await rig.Driver.SetGroupValueAsync(rig.Group(2, 3), Switch, true)).Value!;

        Assert.True(r.IsComplete);
        Assert.All(r.Nodes, n => Assert.Equal(GroupSendStatus.Sent, n.Status));
        var frame = Assert.Single(rig.Network.GroupFrames);
        Assert.Equal(FunctionType.SendDataMulticast, frame.Function);
        Assert.Equal([2, 3], frame.Nodes);
        Assert.Equal([0x25, 0x01, 0xFF, 0xFF], frame.Bytes);
        await WaitForAsync(() => Count<BinarySwitchSet>(a.ReceivedInGroup) == 1);
        await WaitForAsync(() => Count<BinarySwitchSet>(b.ReceivedInGroup) == 1);
        Assert.Equal(true, rig.Driver.Nodes[2].GetValue(Current));
        Assert.Equal(true, rig.Driver.Nodes[3].GetValue(Current));

        // Reading every node back would fill the radio.
        await Task.Delay(300);
        Assert.Equal(0, Count<BinarySwitchGet>(a.Received));
    }

    [Fact]
    public async Task One_node_gets_a_frame_of_its_own()
    {
        await using var rig = await StartAsync();
        var a = rig.Add(2, supervision: true);
        rig.Add(3, ccs: CommandClasses.MultilevelSwitch);

        var r = (await rig.Driver.SetGroupValueAsync(rig.Group(2, 3), Switch, true)).Value!;

        Assert.Equal(GroupSendStatus.Confirmed, StatusOf(r, 2));
        Assert.Equal(GroupSendStatus.NotSupported, StatusOf(r, 3));
        Assert.True(r.IsComplete);
        Assert.Empty(rig.Network.GroupFrames);
        await WaitForAsync(() => Count<BinarySwitchSet>(a.Received) == 1);
    }

    [Fact]
    public async Task The_whole_network_gets_a_broadcast()
    {
        await using var rig = await StartAsync();
        rig.Driver.GetOrAddNode(MockNetwork.ControllerId);
        rig.Add(2);
        rig.Add(3, ccs: CommandClasses.MultilevelSwitch);
        var id = BasicCc.TargetValue();

        var r = (await rig.Driver.SetGroupValueAsync(rig.Driver.GetBroadcastGroup(), id, 0)).Value!;

        Assert.Equal([2, 3], r.Nodes.Select(n => (int)n.NodeId));
        var frame = Assert.Single(rig.Network.GroupFrames);
        Assert.Equal(FrameType.Broadcast, frame.Type);
        Assert.Equal([0x20, 0x01, 0x00], frame.Bytes);
    }

    [Fact]
    public async Task Nodes_with_different_security_get_different_frames()
    {
        await using var rig = await StartAsync();
        rig.Add(2);
        rig.Add(3);
        var c = rig.Add(4, SecurityClass.S2Unauthenticated);
        var d = rig.Add(5, SecurityClass.S2Unauthenticated);
        var e = rig.Add(6, SecurityClass.S2Authenticated);
        var f = rig.Add(7, SecurityClass.S0Legacy);

        var r = (await rig.Driver.SetGroupValueAsync(rig.Driver.GetBroadcastGroup(), Switch, true)).Value!;

        Assert.True(r.IsComplete);
        // A broadcast would be heard by all of them, so it is not used.
        Assert.Equal(2, rig.Network.GroupFrames.Count);
        Assert.All(rig.Network.GroupFrames, g => Assert.Equal(FrameType.Multicast, g.Type));
        await WaitForAsync(() => new[] { c, d, e, f }.All(n => Count<BinarySwitchSet>(n.Received) == 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task S2_nodes_are_brought_in_sync_by_the_follow_up_and_decrypt_the_next_multicast(bool supervision)
    {
        await using var rig = await StartAsync();
        MockNode[] nodes = [rig.Add(2, SecurityClass.S2Unauthenticated, supervision: supervision), rig.Add(3, SecurityClass.S2Unauthenticated, supervision: supervision)];
        var group = rig.Group(2, 3);
        var expected = supervision ? GroupSendStatus.Confirmed : GroupSendStatus.Sent;

        var first = (await rig.Driver.SetGroupValueAsync(group, Switch, true)).Value!;
        Assert.All(first.Nodes, n => Assert.Equal(expected, n.Status));
        Assert.All(nodes, n => Assert.Equal(0, n.ReceivedInGroup.Count)); // they cannot know the group yet
        if (supervision) await WaitForAsync(() => nodes.All(n => n.MulticastStates == 1));
        else await Task.Delay(300); // one that says so late gets the state with the next multicast

        for (var i = 1; i <= 7; i++)
        {
            var next = (await rig.Driver.SetGroupValueAsync(group, Switch, i % 2 == 0)).Value!;
            Assert.All(next.Nodes, n => Assert.Equal(expected, n.Status));
            var rounds = i;
            await WaitForAsync(() => nodes.All(n => Count<BinarySwitchSet>(n.ReceivedInGroup) == rounds && Count<BinarySwitchSet>(n.Received) == rounds + 1));
        }
        Assert.All(nodes, n => Assert.Equal(1, n.MulticastStates));
        Assert.All(rig.Network.GroupFrames, g => Assert.Equal(0x9F, g.Bytes[0]));
    }

    [Fact]
    public async Task A_node_that_missed_too_many_multicasts_is_synced_again()
    {
        await using var rig = await StartAsync();
        var a = rig.Add(2, SecurityClass.S2Unauthenticated, supervision: true);
        rig.Add(3, SecurityClass.S2Unauthenticated, supervision: true);
        var group = rig.Group(2, 3);
        await rig.Driver.SetGroupValueAsync(group, Switch, true);

        a.MissesMulticast = true; // the follow-ups still move it on, so make it lose more than it searches for
        for (var i = 0; i < 6; i++) await rig.Driver.SetGroupValueAsync(group, Switch, i % 2 == 0);
        a.MissesMulticast = false;
        a.Context.SecurityManager2!.StorePeerMpan(MockNetwork.ControllerId, 1, new byte[16]);
        await rig.Driver.SetGroupValueAsync(group, Switch, true);
        await WaitForAsync(() => a.MulticastStates == 2);
        await rig.Driver.SetGroupValueAsync(group, Switch, false);
        await WaitForAsync(() => Count<BinarySwitchSet>(a.ReceivedInGroup) == 1);
        await WaitForAsync(() => a.MulticastStates == 2);
    }

    [Fact]
    public async Task An_s2_network_of_one_class_gets_an_encrypted_broadcast()
    {
        await using var rig = await StartAsync();
        var a = rig.Add(2, SecurityClass.S2Unauthenticated, supervision: true);
        rig.Add(3, SecurityClass.S2Unauthenticated, supervision: true);

        for (var i = 0; i < 2; i++) Assert.True((await rig.Driver.SetGroupValueAsync(rig.Driver.GetBroadcastGroup(), Switch, true)).Value!.IsComplete);

        Assert.All(rig.Network.GroupFrames, g => Assert.Equal(FrameType.Broadcast, g.Type));
        await WaitForAsync(() => Count<BinarySwitchSet>(a.ReceivedInGroup) == 1);
    }

    [Fact]
    public async Task One_node_that_fails_does_not_stop_the_others()
    {
        await using var rig = await StartAsync();
        var a = rig.Add(2, SecurityClass.S2Unauthenticated, supervision: true);
        rig.Add(3, SecurityClass.S2Unauthenticated, supervision: true).Acks = false;
        rig.Add(4, SecurityClass.S2Unauthenticated, supervision: true);
        a.SupervisionAnswer = SupervisionStatus.Fail;

        var r = (await rig.Driver.SetGroupValueAsync(rig.Group(2, 3, 4), Switch, true)).Value!;

        Assert.False(r.IsComplete);
        Assert.Equal([2, 3], r.Missed.Select(m => (int)m.NodeId));
        Assert.Equal(ZWaveErrors.SupervisionFailed, r.Nodes[0].Error!.Code);
        Assert.Equal(GroupSendStatus.Confirmed, StatusOf(r, 4));
        Assert.Null(rig.Driver.Nodes[3].GetValue(Current));
        Assert.Equal(true, rig.Driver.Nodes[4].GetValue(Current));
    }

    [Fact]
    public async Task Sleeping_nodes_are_reported_and_not_waited_for()
    {
        await using var rig = await StartAsync();
        rig.Add(2);
        rig.Add(3);
        var sleeper = rig.Add(4);
        rig.Driver.Nodes[4].Protocol = new NodeProtocolInfo { IsListening = false, FrequentListening = FrequentListening.No };

        var r = (await rig.Driver.SetGroupValueAsync(rig.Group(2, 3, 4), Switch, true).WaitAsync(TimeSpan.FromSeconds(5))).Value!;

        Assert.Equal(GroupSendStatus.Asleep, StatusOf(r, 4));
        Assert.Equal([2, 3], Assert.Single(rig.Network.GroupFrames).Nodes);
        Assert.Null(rig.Driver.Nodes[4].GetValue(Switch));
        Assert.Empty(sleeper.Frames);
    }

    [Fact]
    public async Task A_plain_multicast_that_a_node_missed_goes_to_each_node()
    {
        await using var rig = await StartAsync();
        var a = rig.Add(2);
        rig.Add(3).Acks = false;

        var r = (await rig.Driver.SetGroupValueAsync(rig.Group(2, 3), Switch, true)).Value!;

        Assert.Equal(GroupSendStatus.Sent, StatusOf(r, 2));
        Assert.Equal(GroupSendStatus.Failed, StatusOf(r, 3));
        await WaitForAsync(() => Count<BinarySwitchSet>(a.Received) == 1);
    }

    [Fact]
    public async Task The_lowest_version_decides_how_a_command_is_written()
    {
        await using var rig = await StartAsync();
        rig.Add(2, version: 4, ccs: CommandClasses.MultilevelSwitch);
        rig.Add(3, version: 1, ccs: CommandClasses.MultilevelSwitch);

        await rig.Driver.SetGroupValueAsync(rig.Group(2, 3), new ValueId(CommandClasses.MultilevelSwitch, 0, "targetValue"), 50);

        Assert.Equal([0x26, 0x01, 50, 0xFF], Assert.Single(rig.Network.GroupFrames).Bytes);
        Assert.Equal(1, rig.Group(2, 3).GetVersion(CommandClasses.MultilevelSwitch));
    }

    [Fact]
    public async Task On_at_the_last_level_is_read_back_in_a_group_but_not_after_a_broadcast()
    {
        await using var rig = await StartAsync();
        var a = rig.Add(2, version: 4, ccs: CommandClasses.MultilevelSwitch);
        rig.Add(3, version: 4, ccs: CommandClasses.MultilevelSwitch);
        var id = new ValueId(CommandClasses.MultilevelSwitch, 0, "targetValue");

        await rig.Driver.SetGroupValueAsync(rig.Driver.GetBroadcastGroup(), id, 255);
        await Task.Delay(300);
        Assert.Equal(0, Count<MultilevelSwitchGet>(a.Received));
        await rig.Driver.SetGroupValueAsync(rig.Group(2, 3), id, 255);
        for (var i = 0; i < 100 && Count<MultilevelSwitchGet>(a.Received) == 0; i++) await Task.Delay(20);
        await WaitForAsync(() => Count<MultilevelSwitchGet>(a.Received) == 1);
    }

    [Fact]
    public async Task Without_a_multicast_function_every_node_gets_its_own_frame()
    {
        await using var rig = await StartAsync();
        var a = rig.Add(2);
        var b = rig.Add(3);
        rig.Host.Context.SupportedFunctions = new HashSet<FunctionType> { FunctionType.SendData };
        await rig.Driver.SetGroupValueAsync(rig.Group(2, 3), Switch, true);
        Assert.Empty(rig.Network.GroupFrames);
        await WaitForAsync(() => Count<BinarySwitchSet>(a.Received) == 1);
        await WaitForAsync(() => Count<BinarySwitchSet>(b.Received) == 1);

        rig.Host.Context.SupportedFunctions = new HashSet<FunctionType> { FunctionType.SendData, FunctionType.SendDataMulticastBridge };
        await rig.Driver.SetGroupValueAsync(rig.Group(2, 3), Switch, false);
        Assert.Equal(FunctionType.SendDataMulticastBridge, Assert.Single(rig.Network.GroupFrames).Function);
    }

    [Fact]
    public async Task Commands_for_one_node_and_questions_are_refused()
    {
        await using var rig = await StartAsync();
        rig.Add(2, ccs: [CommandClasses.UserCode, CommandClasses.BinarySwitch]);
        rig.Add(3, ccs: [CommandClasses.UserCode, CommandClasses.BinarySwitch]);

        Assert.True((await rig.Driver.SendToGroupAsync(rig.Group(2, 3), _ => new BinarySwitchGet())).IsFailure);
        Assert.True((await rig.Driver.SendToGroupAsync(rig.Group(2, 3), _ => new AssociationSet(1, [1]))).IsFailure);
        Assert.True((await rig.Driver.SetGroupValueAsync(rig.Group(2, 3), new ValueId(CommandClasses.MultilevelSwitch, 0, "targetValue"), 1)).IsFailure);
        Assert.True((await rig.Driver.SendToGroupAsync(rig.Group(2, 3), _ => new BinarySwitchSet(true))).IsSuccess);
        Assert.True(rig.Driver.GetMulticastGroup([]).IsFailure);
        Assert.True(rig.Driver.GetMulticastGroup([2, 99]).IsFailure);
    }

    [Fact]
    public async Task Endpoints_and_the_values_of_a_group()
    {
        await using var rig = await StartAsync();
        rig.Add(2);
        rig.Add(3);
        foreach (ushort id in new ushort[] { 2, 3 })
        {
            var node = rig.Driver.Nodes[id];
            node.SetCc(CommandClasses.MultiChannel, new CcSupport(true, Version: 4));
            node.SetCc(CommandClasses.BinarySwitch, new CcSupport(true, Version: id == 2 ? (byte)1 : (byte)2), 1);
            node.SetMetadata(Switch with { Endpoint = 1 }, new ValueMetadata { Kind = ValueKind.Boolean, Writeable = true });
            node.SetMetadata(Current with { Endpoint = 1 }, new ValueMetadata { Kind = ValueKind.Boolean });
        }
        var group = rig.Group(2, 3);
        Assert.Equal(1, group.EndpointCount);
        var values = group.GetValues();
        Assert.Equal([BasicCc.TargetValue(1), Switch with { Endpoint = 1 }], values.Select(v => v.Id));
        Assert.Equal(2, values[1].CcVersion);
        Assert.All(values, v => Assert.False(v.Metadata.Readable));

        await rig.Driver.SetGroupValueAsync(group, Switch with { Endpoint = 1 }, true);
        Assert.Equal([0x60, 0x0D, 0x00, 0x01, 0x25, 0x01, 0xFF, 0xFF], Assert.Single(rig.Network.GroupFrames).Bytes);
    }

    [Fact]
    public async Task A_supervised_command_that_takes_long_lets_others_go_first()
    {
        await using var rig = await StartAsync();
        var blind = rig.Add(2, supervision: true, ccs: CommandClasses.MultilevelSwitch);
        var other = rig.Add(3);
        blind.Handler = cc => [];
        blind.SupervisionAnswer = SupervisionStatus.Working;
        blind.MoreUpdates = true;
        var slow = rig.Driver.SetValueAsync(2, new ValueId(CommandClasses.MultilevelSwitch, 0, "targetValue"), 10);
        for (var i = 0; i < 100 && blind.Received.Count == 0; i++) await Task.Delay(10);

        Assert.True((await rig.Driver.SetValueAsync(3, Switch, true).WaitAsync(TimeSpan.FromSeconds(4))).IsSuccess);
        Assert.False(slow.IsCompleted);
        blind.Send(new SupervisionReport(blind.LastSupervisionSession, SupervisionStatus.Success));
        Assert.True((await slow.WaitAsync(TimeSpan.FromSeconds(4))).IsSuccess);
        await WaitForAsync(() => Count<BinarySwitchSet>(other.Received) == 1);
    }
}
