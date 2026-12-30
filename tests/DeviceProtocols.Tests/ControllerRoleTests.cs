using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>What the driver does with commands nobody waits for: answers, events, filters and security rules.</summary>
public class ControllerRoleTests
{
    private static readonly byte[] Key = Convert.FromHexString("0102030405060708090A0B0C0D0E0F10");
    private static readonly byte[] S0Key = Convert.FromHexString("A0A1A2A3A4A5A6A7A8A9AAABACADAEAF");
    private static Dictionary<SecurityClass, byte[]> Keys => new() { [SecurityClass.S2Unauthenticated] = Key, [SecurityClass.S0Legacy] = S0Key };

    private sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required MockNetwork Network { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZWaveDriver Driver { get; init; }
        public RecordedList<ValueNotificationEventArgs> Events { get; } = [];
        public RecordedList<NodeNotificationEventArgs> Notifications { get; } = [];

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
            ReportTimeout = TimeSpan.FromMilliseconds(500),
            NonceTimeout = TimeSpan.FromMilliseconds(500),
            VerifyDelay = TimeSpan.FromMilliseconds(150),
            VerifyDelayFast = TimeSpan.FromMilliseconds(100),
            NetworkKeys = keys ? Keys : [],
        });
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        var rig = new Rig { Fake = fake, Network = network, Host = host, Driver = driver };
        driver.ValueNotification += e => { lock (rig.Events) rig.Events.Add(e); };
        driver.NodeNotification += e => { lock (rig.Notifications) rig.Notifications.Add(e); };
        return rig;
    }

    private static async Task WaitUntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++) await Task.Delay(10);
        Assert.True(done(), "Timed out.");
    }

    private static List<T> Got<T>(MockNode node) where T : CommandClass
    {
        lock (node.Received) return [.. node.Received.OfType<T>()];
    }

    private static async Task<T> AskAsync<T>(MockNode node, CommandClass question) where T : CommandClass
    {
        node.Send(question);
        await WaitUntilAsync(() => Got<T>(node).Count > 0);
        return Got<T>(node)[^1];
    }

    // ── Answers ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Nodes_get_answers_about_the_controller()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));

        var plus = await AskAsync<ZWavePlusInfoReport>(node, new ZWavePlusInfoGet());
        Assert.Equal((byte)2, plus.ZWavePlusVersion);
        Assert.Equal((byte)0, plus.RoleType);
        Assert.Equal(0xFFFF, (await AskAsync<ManufacturerSpecificReport>(node, new ManufacturerSpecificGet())).ManufacturerId);
        Assert.Equal(DeviceIdType.PseudoRandom,
            (await AskAsync<ManufacturerSpecificDeviceSpecificReport>(node, new ManufacturerSpecificDeviceSpecificGet(DeviceIdType.FactoryDefault))).Type);
        Assert.Equal(2, (await AskAsync<VersionReport>(node, new VersionGet())).FirmwareVersions.Count);
        Assert.False((await AskAsync<VersionCapabilitiesReport>(node, new VersionCapabilitiesGet())).SupportsZWaveSoftwareGet);
        Assert.Equal(DateTime.Now.Year, (await AskAsync<TimeDateReport>(node, new TimeDateGet())).Year);
        await AskAsync<TimeTimeReport>(node, new TimeTimeGet());
        await AskAsync<TimeTimeOffsetReport>(node, new TimeTimeOffsetGet());
    }

    [Theory]
    [InlineData(CommandClasses.BinarySwitch, true)]
    [InlineData(CommandClasses.Hail, false)]
    [InlineData(CommandClasses.ManufacturerProprietary, false)]
    [InlineData(CommandClasses.ZWaveProtocol, false)]
    public async Task Command_class_versions_are_told(CommandClasses cc, bool supported)
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        var report = await AskAsync<VersionCommandClassReport>(node, new VersionCommandClassGet(cc));
        Assert.Equal(cc, report.RequestedCc);
        Assert.Equal(supported ? CcRegistry.ImplementedVersion(cc) : 0, report.CcVersion);
    }

    [Fact]
    public async Task The_controller_has_one_lifeline_with_one_place()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        Assert.Equal(1, (await AskAsync<AssociationSupportedGroupingsReport>(node, new AssociationSupportedGroupingsGet())).GroupCount);
        Assert.Equal("Lifeline", (await AskAsync<AssociationGroupInfoNameReport>(node, new AssociationGroupInfoNameGet(1))).Name);

        node.Send(new SupervisionGet(1, new AssociationSet(1, [5])));
        await WaitUntilAsync(() => Got<SupervisionReport>(node).Count == 1);
        Assert.Equal(SupervisionStatus.Success, Got<SupervisionReport>(node)[0].Status);
        Assert.Equal([5], (await AskAsync<AssociationReport>(node, new AssociationGet(1))).NodeIds);

        // The group is full, and there is no group 2.
        node.Send(new SupervisionGet(2, new AssociationSet(1, [6])));
        await WaitUntilAsync(() => Got<SupervisionReport>(node).Count == 2);
        node.Send(new SupervisionGet(3, new AssociationSet(2, [5])));
        await WaitUntilAsync(() => Got<SupervisionReport>(node).Count == 3);
        Assert.All(Got<SupervisionReport>(node).Skip(1), r => Assert.Equal(SupervisionStatus.Fail, r.Status));

        node.Send(new AssociationRemove(1));
        await WaitUntilAsync(() => rig.Driver.ControllerAssociations.Count == 0);
    }

    [Fact]
    public async Task Identify_is_raised_and_reported_back()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        var asked = new TaskCompletionSource<ushort>();
        rig.Driver.IdentifyRequested += n => asked.TrySetResult(n.Id);

        Assert.Equal([3, 4, 5], (await AskAsync<IndicatorSupportedReport>(node, new IndicatorSupportedGet(0))).SupportedProperties);
        node.Send(new IndicatorSet([new IndicatorObject(0x50, 3, 8), new IndicatorObject(0x50, 4, 3), new IndicatorObject(0x50, 5, 6)]));
        Assert.Equal(5, await asked.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal([8, 3, 6], (await AskAsync<IndicatorReport>(node, new IndicatorGet(0x50))).Values!.Select(v => v.NumericValue));
    }

    [Fact]
    public async Task Powerlevel_is_remembered_and_a_bad_test_is_refused()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        node.Send(new PowerlevelSet(Powerlevel.Minus3dBm, 60));
        await Task.Delay(50);
        var level = await AskAsync<PowerlevelReport>(node, new PowerlevelGet());
        Assert.Equal(Powerlevel.Minus3dBm, level.Powerlevel);
        Assert.InRange(level.Timeout!.Value, 55, 60);

        node.Send(new SupervisionGet(4, new PowerlevelTestNodeSet(77, Powerlevel.NormalPower, 5)));
        await WaitUntilAsync(() => Got<SupervisionReport>(node).Count == 1);
        Assert.Equal(SupervisionStatus.Fail, Got<SupervisionReport>(node)[0].Status);
    }

    [Theory]
    [InlineData("200132", SupervisionStatus.NoSupport)] // Basic Set: a controller must not support it
    [InlineData("250132", SupervisionStatus.Success)]
    [InlineData("26010A", SupervisionStatus.Success)]
    [InlineData("F0010A", SupervisionStatus.NoSupport)] // not a known command class
    public async Task Supervised_commands_get_an_honest_status(string command, SupervisionStatus expected)
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        var bytes = Convert.FromHexString(command);
        rig.Network.SendToController(5, [0x6C, 0x01, 0x07, (byte)bytes.Length, .. bytes]);
        await WaitUntilAsync(() => Got<SupervisionReport>(node).Count == 1);
        Assert.Equal(expected, Got<SupervisionReport>(node)[0].Status);
    }

    // ── Security ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Plain_commands_of_an_s2_node_are_dropped()
    {
        await using var rig = await StartAsync(keys: true);
        var node = rig.Network.Add(new MockNode(2, Keys, SecurityClass.S2Unauthenticated));
        var known = rig.Driver.GetOrAddNode(2);
        foreach (var c in SecurityClasses.Order) known.SetSecurityClass(c, c == SecurityClass.S2Unauthenticated);

        node.Send(new BinarySwitchReport(true)); // could be forged by anybody
        await Task.Delay(150);
        Assert.Null(known.GetValue(BinarySwitchCc.CurrentValue()));

        node.SendS2(new BinarySwitchReport(true));
        await WaitUntilAsync(() => known.GetValue(BinarySwitchCc.CurrentValue()) is true);
    }

    [Fact]
    public async Task An_s0_node_may_send_only_what_it_lists_as_insecure_in_plain()
    {
        await using var rig = await StartAsync(keys: true);
        var node = rig.Network.Add(new MockNode(3, Keys, SecurityClass.S0Legacy));
        var known = rig.Driver.GetOrAddNode(3);
        foreach (var c in SecurityClasses.Order) known.SetSecurityClass(c, c == SecurityClass.S0Legacy);
        known.SetCc(CommandClasses.BinarySwitch, new CcSupport(true, Secure: true));
        known.SetCc(CommandClasses.Battery, new CcSupport(true));

        node.Send(new BinarySwitchReport(true));
        node.Send(new BatteryReport(50));
        await WaitUntilAsync(() => known.GetValue(BatteryCc.Level()) is 50);
        Assert.Null(known.GetValue(BinarySwitchCc.CurrentValue()));
    }

    [Fact]
    public async Task Secure_command_classes_are_told_only_with_the_highest_class()
    {
        await using var rig = await StartAsync(keys: true);
        var node = rig.Network.Add(new MockNode(2, Keys, SecurityClass.S2Unauthenticated));
        var known = rig.Driver.GetOrAddNode(2);
        foreach (var c in SecurityClasses.Order) known.SetSecurityClass(c, c == SecurityClass.S2Unauthenticated);

        node.SendS2(new Security2CommandsSupportedGet());
        await WaitUntilAsync(() => Got<Security2CommandsSupportedReport>(node).Count == 1);
        var list = Got<Security2CommandsSupportedReport>(node)[0].SupportedCommandClasses;
        Assert.Contains(CommandClasses.Version, list);
        Assert.DoesNotContain(CommandClasses.Security2, list);
        Assert.DoesNotContain(CommandClasses.Supervision, list); // listed openly already
    }

    [Fact]
    public async Task A_get_by_multicast_is_not_answered()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        rig.Network.SendToController(5, [0x86, 0x11], status: 0x08);
        await Task.Delay(150);
        Assert.Empty(Got<VersionReport>(node));
    }

    // ── Events and filters ──────────────────────────────────────────────────

    private static List<object?> Scenes(Rig rig)
    {
        lock (rig.Events) return [.. rig.Events.Where(e => e.Id.CommandClass == CommandClasses.CentralScene).Select(e => e.Value)];
    }

    [Fact]
    public async Task A_repeated_scene_is_raised_once_and_a_lost_release_is_made_up_for()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        node.Send(new CentralSceneNotification(1, CentralSceneKey.KeyPressed, 1));
        node.Send(new CentralSceneNotification(1, CentralSceneKey.KeyPressed, 1));
        node.Send(new CentralSceneNotification(2, CentralSceneKey.KeyHeldDown, 1, false));
        await WaitUntilAsync(() => Scenes(rig).Count == 3); // the release comes by itself
        Assert.Equal([(int)CentralSceneKey.KeyPressed, (int)CentralSceneKey.KeyHeldDown, (int)CentralSceneKey.KeyReleased], Scenes(rig));

        // The real release after that is not raised again, and tells that the node repeats slowly.
        node.Send(new CentralSceneNotification(3, CentralSceneKey.KeyReleased, 1));
        await WaitUntilAsync(() => rig.Driver.GetOrAddNode(5).GetValue(CentralSceneCc.SlowRefresh()) is true);
        Assert.Equal(3, Scenes(rig).Count);
    }

    [Fact]
    public async Task Pressing_another_key_releases_the_held_one()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        node.Send(new CentralSceneNotification(1, CentralSceneKey.KeyHeldDown, 1, true));
        node.Send(new CentralSceneNotification(2, CentralSceneKey.KeyPressed, 2));
        await WaitUntilAsync(() => Scenes(rig).Count == 3);
        lock (rig.Events)
            Assert.Equal(["1", "1", "2"], rig.Events.Select(e => Assert.IsType<string>(e.Id.PropertyKey)).Select(k => k.TrimStart('0')));
    }

    [Fact]
    public async Task A_repeated_key_code_is_raised_once()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        for (var i = 0; i < 2; i++) node.Send(new EntryControlNotification(9, EntryControlDataType.None, EntryControlEventType.ArmAway));
        node.Send(new EntryControlNotification(10, EntryControlDataType.None, EntryControlEventType.DisarmAll));
        await WaitUntilAsync(() => { lock (rig.Events) return rig.Events.Count >= 2; });
        await Task.Delay(50);
        lock (rig.Events) Assert.Equal(2, rig.Events.Count);
    }

    [Fact]
    public async Task Low_battery_and_dimming_are_notified()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        node.Send(new BatteryReport(0xFF));
        node.Send(new MultilevelSwitchStartLevelChange(CL.DeviceProtocols.Protocols.ZWave.Cc.Application.LevelChangeDirection.Up, true));
        node.Send(new MultilevelSwitchStopLevelChange());
        await WaitUntilAsync(() => { lock (rig.Notifications) return rig.Notifications.Count == 3; });
        lock (rig.Notifications)
            Assert.Equal([NodeNotifications.BatteryLow, NodeNotifications.LevelChangeStarted, NodeNotifications.LevelChangeStopped], rig.Notifications.Select(n => n.Name));
    }

    [Fact]
    public async Task A_lock_notification_changes_the_lock_state()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        var known = rig.Driver.GetOrAddNode(5);
        known.SetCc(CommandClasses.DoorLock, new CcSupport(true, Version: 2));
        known.SetCc(CommandClasses.Notification, new CcSupport(true, Version: 8));
        node.Send(new NotificationReport(0, 0, 0x06, 0x01, 0xFF, null, null)); // manual lock
        await WaitUntilAsync(() => known.GetValue(new ValueId(CommandClasses.DoorLock, 0, "currentMode")) is 0xFF);
    }

    [Fact]
    public async Task Idle_resets_only_what_is_active()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        var known = rig.Driver.GetOrAddNode(5);
        known.SetCc(CommandClasses.Notification, new CcSupport(true, Version: 8));
        var motion = NotificationCc.NotificationVariable("Home Security", "Motion sensor status");
        node.Send(new NotificationReport(0, 0, 0x07, 0x08, 0xFF, null, null));
        await WaitUntilAsync(() => known.GetValue(motion) is 8);
        node.Send(new NotificationReport(0, 0, 0x07, 0x00, 0xFF, null, null));
        await WaitUntilAsync(() => known.GetValue(motion) is 0);
        // The other variables of the type were never reported, so they must not appear.
        Assert.Single(known.Values, v => v.Key.Property == "Home Security");
    }

    [Fact]
    public async Task A_wrong_clock_is_set()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        var off = DateTime.Now.AddHours(-3);
        node.Send(new ClockReport(ClockWeekday.Monday, (byte)off.Hour, (byte)off.Minute));
        await WaitUntilAsync(() => Got<ClockSet>(node).Count == 1);
        Assert.NotEqual(off.Hour, Got<ClockSet>(node)[0].Hour);
    }

    [Fact]
    public async Task A_node_that_was_reset_is_removed()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        rig.Driver.GetOrAddNode(5);
        var removed = new TaskCompletionSource<ushort>();
        rig.Driver.NodeRemoved += id => removed.TrySetResult(id);
        rig.Network.FailedNodes.Add(5);
        node.Send(new DeviceResetLocallyNotification());
        await Task.Delay(100);
        node.Acks = false;
        Assert.Equal(5, await removed.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.False(rig.Driver.Nodes.ContainsKey(5));
    }

    // ── Sending ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_busy_node_is_asked_again()
    {
        await using var rig = await StartAsync();
        var asked = 0;
        rig.Network.Add(new MockNode(5)
        {
            Handler = cc => cc is BinarySwitchGet
                ? [Interlocked.Increment(ref asked) == 1 ? new ApplicationBusy(ApplicationStatusKind.TryAgainInWaitTime, 1) : new BinarySwitchReport(true)]
                : [],
        });
        Assert.True((await rig.Driver.GetAsync(new BinarySwitchGet { NodeId = 5 })).ValueOrThrow().CurrentValue);
        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task A_split_report_is_merged()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new MockNode(5)
        {
            Handler = cc => cc is AssociationGet ? [new AssociationReport(1, 5, [1, 2], 1), new AssociationReport(1, 5, [3], 0)] : [],
        });
        Assert.Equal([1, 2, 3], (await rig.Driver.GetAsync(new AssociationGet(1) { NodeId = 5 })).ValueOrThrow().NodeIds);
    }

    [Fact]
    public async Task An_unconfirmed_set_is_read_back()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5) { Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(false)] : [] });
        (await rig.Driver.SetValueAsync(5, BinarySwitchCc.TargetValue(), true)).ThrowIfFailure();
        var known = rig.Driver.GetOrAddNode(5);
        Assert.Equal(true, known.GetValue(BinarySwitchCc.CurrentValue()));
        await WaitUntilAsync(() => known.GetValue(BinarySwitchCc.CurrentValue()) is false); // it did not switch
        Assert.Single(Got<BinarySwitchGet>(node));
    }

    [Fact]
    public async Task A_report_with_the_expected_value_saves_the_read()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5) { AnswerDelay = TimeSpan.FromMilliseconds(20), Handler = cc => cc is BinarySwitchSet ? [new BinarySwitchReport(true)] : [] });
        (await rig.Driver.SetValueAsync(5, BinarySwitchCc.TargetValue(), true)).ThrowIfFailure();
        await Task.Delay(400);
        Assert.Empty(Got<BinarySwitchGet>(node));
    }

    [Fact]
    public async Task Restoring_the_last_level_does_not_invent_one()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new MockNode(5) { Handler = cc => cc is MultilevelSwitchGet ? [new MultilevelSwitchReport(42)] : [] });
        (await rig.Driver.SetValueAsync(5, MultilevelSwitchCc.TargetValue(), 255)).ThrowIfFailure();
        var known = rig.Driver.GetOrAddNode(5);
        Assert.Null(known.GetValue(MultilevelSwitchCc.CurrentValue()));
        await WaitUntilAsync(() => known.GetValue(MultilevelSwitchCc.CurrentValue()) is 42);
    }

    [Fact]
    public async Task Supervision_a_node_refuses_is_not_tried_again()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5) { SupervisionAnswer = SupervisionStatus.NoSupport });
        rig.Driver.GetOrAddNode(5).SetCc(CommandClasses.Supervision, new CcSupport(true, Version: 1));
        for (var i = 0; i < 2; i++)
            Assert.True((await rig.Driver.SendCommandAsync(new BinarySwitchSet(true) { NodeId = 5 }, new SendCommandOptions { UseSupervision = true })).IsSuccess);
        lock (node.Frames) Assert.Equal([0x6C, 0x25, 0x25], node.Frames.Select(f => (int)f[0]));
    }

    [Fact]
    public async Task A_known_security_class_survives_a_lost_answer()
    {
        await using var rig = await StartAsync(keys: true);
        rig.Network.Add(new MockNode(2, Keys, SecurityClass.S2Unauthenticated) { Nif = [CommandClasses.Security2, CommandClasses.BinarySwitch] });
        var known = rig.Driver.GetOrAddNode(2);
        foreach (var c in SecurityClasses.Order) known.SetSecurityClass(c, c == SecurityClass.S2Unauthenticated);
        (await rig.Driver.InterviewNodeAsync(2)).ThrowIfFailure(); // the node never answers Commands Supported Get
        Assert.Equal(SecurityClass.S2Unauthenticated, known.HighestSecurityClass);
    }

    [Fact]
    public async Task Another_controller_can_have_its_node_secured()
    {
        await using var rig = await StartAsync();
        var sender = rig.Network.Add(new MockNode(3)
        {
            Protocol = new NodeProtocolInfo { IsListening = true, IsRouting = true, NodeType = NodeType.Controller, HasSpecificDeviceClass = true },
        });
        var known = rig.Driver.GetOrAddNode(3);
        known.Protocol = sender.Protocol;
        foreach (var c in SecurityClasses.Order) known.SetSecurityClass(c, false);
        rig.Network.Add(new MockNode(9) { Nif = [CommandClasses.BinarySwitch], Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(true)] : [] });

        // Asked by a node that is no controller: refused.
        var other = rig.Network.Add(new MockNode(4));
        other.Send(new SupervisionGet(1, new InclusionControllerInitiate(9, InclusionControllerStep.ProxyInclusion)));
        await WaitUntilAsync(() => Got<SupervisionReport>(other).Count == 1);
        Assert.Equal(SupervisionStatus.Fail, Got<SupervisionReport>(other)[0].Status);

        sender.Send(new InclusionControllerInitiate(9, InclusionControllerStep.ProxyInclusion));
        await WaitUntilAsync(() => Got<InclusionControllerComplete>(sender).Count == 1);
        Assert.Equal(InclusionControllerStatus.Ok, Got<InclusionControllerComplete>(sender)[0].Status);
        Assert.True(rig.Driver.Nodes[9].IsReady);
    }
}
