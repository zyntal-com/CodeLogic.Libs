using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Catalog.Fibaro;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using DeviceProtocols.Tests.Mocks;
using static DeviceProtocols.Tests.DeviceHandlerTests;

namespace DeviceProtocols.Tests;

/// <summary>What devices do differently from the specification: every option of <see cref="DeviceQuirks"/>.</summary>
public class DeviceQuirkTests
{
    private class Quirky(DeviceQuirks quirks) : ZWavePart
    {
        public override DeviceQuirks Quirks => quirks;
    }

    private static Task<Rig> StartAsync(DeviceQuirks quirks) => DeviceHandlerTests.StartAsync(TestDevice.ForPart(() => new Quirky(quirks)));

    private static MockNode Node(ushort id, CommandClasses[] nif, Func<CommandClass, IEnumerable<CommandClass>?>? handler = null, (ushort, ushort, ushort)? product = null, string firmware = "1.5") => new(id)
    {
        Nif = [CommandClasses.ManufacturerSpecific, .. nif],
        Handler = cc => handler?.Invoke(cc) ?? cc switch
        {
            ManufacturerSpecificGet => [new ManufacturerSpecificReport(product?.Item1 ?? 0x1234, product?.Item2 ?? 1, product?.Item3 ?? 1)],
            VersionGet => [new VersionReport((CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability.ZWaveLibraryType)3, "4.5", [firmware], null)],
            VersionCommandClassGet v => [new VersionCommandClassReport(v.RequestedCc, 1)],
            BinarySwitchGet => [new BinarySwitchReport(false)],
            _ => [],
        },
    };

    private static async Task<ZWaveNode> InterviewAsync(Rig rig, MockNode mock)
    {
        rig.Network.Add(mock);
        (await rig.Driver.InterviewNodeAsync(mock.Id)).ThrowIfFailure();
        return rig.Driver.Nodes[mock.Id];
    }

    private static int Asked<T>(MockNode mock) where T : CommandClass { lock (mock.Received) return mock.Received.OfType<T>().Count(); }

    [Fact]
    public async Task Command_classes_are_added_and_removed()
    {
        await using var rig = await StartAsync(new DeviceQuirks
        {
            AddedClasses = [new(CommandClasses.BinarySwitch), new(CommandClasses.CentralScene) { IsSupported = false, IsControlled = true }],
            RemovedClasses = [new(CommandClasses.Battery, EndpointSet.All)],
        });
        var mock = Node(5, [CommandClasses.Battery, CommandClasses.Version]);
        var node = await InterviewAsync(rig, mock);
        Assert.True(node.Supports(CommandClasses.BinarySwitch));
        Assert.Equal(false, node.GetValue(BinarySwitchCc.CurrentValue())); // it was interviewed
        Assert.True(node.GetCc(CommandClasses.CentralScene)!.IsControlled);
        Assert.False(node.Supports(CommandClasses.Battery));
        Assert.Equal(0, Asked<BatteryGet>(mock));

        mock.Send(new BatteryReport(50)); // ignored
        mock.Send(new BinarySwitchReport(true));
        await WaitUntilAsync(() => node.GetValue(BinarySwitchCc.CurrentValue()) is true);
        Assert.Null(node.GetValue(BatteryCc.Level()));
    }

    [Fact]
    public async Task Basic_and_set_commands_mean_what_the_device_means()
    {
        await using var rig = await StartAsync(new DeviceQuirks { BasicSet = BasicSetMeaning.Mapped, BasicReport = BasicReportMeaning.Plain, SetsAreReports = [CommandClasses.ThermostatMode], LevelSetIsEvent = true });
        var mock = Node(5, [CommandClasses.BinarySwitch]);
        var node = await InterviewAsync(rig, mock);
        var events = new RecordedList<ValueId>();
        rig.Driver.ValueNotification += e => events.Add(e.Id);

        mock.Send(new BasicSet(0xFF)); // the state of the switch
        await WaitUntilAsync(() => node.GetValue(BinarySwitchCc.CurrentValue()) is true);
        mock.Send(new BasicReport(0)); // only a Basic value
        await WaitUntilAsync(() => node.GetValue(BasicCc.CurrentValue()) is 0);
        Assert.Equal(true, node.GetValue(BinarySwitchCc.CurrentValue()));
        mock.Send(new ThermostatModeSet(1));
        await WaitUntilAsync(() => node.GetValue(ThermostatModeCc.Mode()) is 1);
        mock.Send(new MultilevelSwitchSet(10));
        await WaitUntilAsync(() => events.Contains(MultilevelSwitchCc.EventValue()));
    }

    [Fact]
    public async Task Old_alarms_become_notifications_with_the_user_or_the_battery()
    {
        await using var rig = await StartAsync(new DeviceQuirks
        {
            Alarms = [new(19, null, 6, 6, LevelIs: "userId"), new(22, 1, 6, 2), new(167, null, 8, 10, LevelIs: "batteryLevel")],
        });
        var mock = Node(5, [CommandClasses.Notification]);
        var node = await InterviewAsync(rig, mock);
        var reports = new RecordedList<NotificationReport>();
        rig.Driver.CommandReceived += c => { if (c.Command is NotificationReport r) reports.Add(r); };

        mock.Send(new NotificationReport(alarmType: 19, alarmLevel: 4));
        mock.Send(new NotificationReport(alarmType: 22, alarmLevel: 9)); // another level: not known
        mock.Send(new NotificationReport(alarmType: 167, alarmLevel: 12));
        await WaitUntilAsync(() => reports.Count == 3);
        var all = reports.ToList();
        Assert.Equal(((byte?)6, (byte?)6, 4L), (all[0].NotificationType, all[0].NotificationEvent, ((IReadOnlyDictionary<string, long>)all[0].EventParameters!)["userId"]));
        Assert.Null(all[1].NotificationType);
        Assert.Equal(12L, ((IReadOnlyDictionary<string, long>)all[2].EventParameters!)["batteryLevel"]);
        Assert.Contains(6, NotificationCc.ToIntList(node.GetValue(NotificationCc.SupportedNotificationTypes()))!);
    }

    [Fact]
    public async Task The_handle_of_Hoppe_reports_tilted_and_closed()
    {
        await using var rig = await DeviceHandlerTests.StartAsync();
        var mock = Node(5, [CommandClasses.Notification, CommandClasses.Version], product: (0x0313, 0x0701, 0x0002));
        var node = await InterviewAsync(rig, mock);
        Assert.Equal("Hoppe E0400Z-EF", node.Device!.Info.FullName);
        var handle = NotificationCc.NotificationVariable("Access Control", "Door handle state");

        mock.Send(new NotificationReport(notificationType: 6, notificationEvent: 1)); // "manual lock" is a closed handle
        await WaitUntilAsync(() => node.GetValue(handle) is 25);
        mock.Send(new NotificationReport(notificationType: 6, notificationEvent: 2));
        await WaitUntilAsync(() => node.GetValue(handle) is 24);
        mock.Send(new NotificationReport(notificationType: 6, notificationEvent: 7)); // not known any more
        await WaitUntilAsync(() => node.GetValue(handle) is null);
    }

    [Fact]
    public async Task A_notification_can_end_another_one()
    {
        await using var rig = await StartAsync(new DeviceQuirks { Notifications = [new(new(5, 4)) { Idles = [new(5, 2)] }] });
        var mock = Node(5, [CommandClasses.Notification]);
        var node = await InterviewAsync(rig, mock);
        var leak = NotificationCc.NotificationVariable("Water Alarm", "Sensor status");
        mock.Send(new NotificationReport(notificationType: 5, notificationEvent: 2));
        await WaitUntilAsync(() => node.GetValue(leak) is 2);
        mock.Send(new NotificationReport(notificationType: 5, notificationEvent: 4));
        await WaitUntilAsync(() => node.GetValue(leak) is 0);
    }

    [Fact]
    public async Task The_device_answers_for_itself()
    {
        await using var rig = await DeviceHandlerTests.StartAsync(TestDevice.ForPart(() => new Answering()));
        var mock = Node(5, [CommandClasses.ThermostatMode], cc => cc is ThermostatModeGet ? [new ThermostatModeReport(1)] : null);
        var node = await InterviewAsync(rig, mock);
        Assert.Equal([0, 1, 31], ((IEnumerable<int>)node.GetValue(ThermostatModeCc.SupportedModes())!).ToArray());
        Assert.Equal(0, Asked<ThermostatModeSupportedGet>(mock));
        Assert.Equal(1, node.GetValue(ThermostatModeCc.Mode())); // this one it was asked
        Assert.Equal("Fully Open", node.GetMetadata(ThermostatModeCc.Mode())!.States![31]);
    }

    private sealed class Answering : ZWavePart
    {
        public Answering()
        {
            Answer<ThermostatModeSupportedGet>(_ => new ThermostatModeSupportedReport([0, 1, 31]));
            Describe(ThermostatModeCc.Mode(), m => m with { States = new Dictionary<long, string> { [0] = "Off", [1] = "Heat", [31] = "Fully Open" } });
        }
    }

    [Fact]
    public async Task Notifications_that_never_end_are_over_after_a_while()
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        await using var host = new CL.DeviceProtocols.Protocols.ZWave.Serial.Host.SerialApiHost(fake);
        (await host.StartAsync()).ThrowIfFailure();
        await using var driver = new CL.DeviceProtocols.Protocols.ZWave.Driver.ZWaveDriver(host, new CL.DeviceProtocols.Protocols.ZWave.Driver.ZWaveDriverOptions
        {
            ReportTimeout = TimeSpan.FromMilliseconds(300), Catalog = TestDevice.ForPart(() => new Quirky(new DeviceQuirks { NotificationsNeedReset = true })),
        }) { NotificationResetDelay = TimeSpan.FromMilliseconds(600) };
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        var mock = network.Add(Node(5, [CommandClasses.Notification]));
        (await driver.InterviewNodeAsync(5)).ThrowIfFailure();
        var leak = NotificationCc.NotificationVariable("Water Alarm", "Sensor status");
        mock.Send(new NotificationReport(notificationType: 5, notificationEvent: 2));
        await WaitUntilAsync(() => driver.Nodes[5].GetValue(leak) is 2);
        await WaitUntilAsync(() => driver.Nodes[5].GetValue(leak) is 0);
    }

    [Fact]
    public async Task Old_values_are_not_read_from_a_device_that_answers_wrongly()
    {
        foreach (var never in new[] { true, false })
        {
            await using var rig = await StartAsync(new DeviceQuirks { NoAutoRefresh = never });
            var mock = Node(5, [CommandClasses.Battery]);
            var node = await InterviewAsync(rig, mock);
            var before = Asked<BatteryGet>(mock);
            await rig.Driver.RefreshStaleValuesAsync(node); // it never reported its battery
            Assert.Equal(never, Asked<BatteryGet>(mock) == before);
        }
    }

    [Fact]
    public async Task A_change_is_read_after_the_delay_the_device_needs()
    {
        await using var rig = await StartAsync(new DeviceQuirks { RefreshDelay = TimeSpan.FromMilliseconds(500) });
        var mock = Node(5, [CommandClasses.BinarySwitch]);
        await InterviewAsync(rig, mock);
        var before = Asked<BinarySwitchGet>(mock);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        rig.Fake.SendRequest(CL.DeviceProtocols.Protocols.ZWave.Serial.FunctionType.ApplicationUpdateRequest, 0x84, 5, 5, 0x04, 0x10, 0x01, 0x72, 0x25);
        await WaitUntilAsync(() => Asked<BinarySwitchGet>(mock) > before);
        Assert.True(clock.ElapsedMilliseconds >= 450, $"{clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Scenes_can_be_more_than_the_association_groups()
    {
        await using var rig = await StartAsync(new DeviceQuirks { SceneGroups = 4 });
        var node = await InterviewAsync(rig, Node(5, [CommandClasses.SceneControllerConfiguration]));
        Assert.NotNull(node.GetMetadata(SceneControllerConfigurationCc.SceneId(4)));
        Assert.Null(node.GetMetadata(SceneControllerConfigurationCc.SceneId(5)));
        (await rig.Driver.SetValueAsync(5, SceneControllerConfigurationCc.SceneId(4), 1)).ThrowIfFailure();
        Assert.True((await rig.Driver.SetValueAsync(5, SceneControllerConfigurationCc.SceneId(5), 1)).IsFailure);
    }

    [Fact]
    public async Task The_device_itself_is_shown_next_to_its_endpoints_only_when_it_does_something_else()
    {
        foreach (var keeps in new[] { true, false })
        {
            await using var rig = await StartAsync(new DeviceQuirks { KeepsRootValues = keeps });
            await InterviewAsync(rig, Strip(5, 0x10, 0x10));
            Assert.Equal(keeps ? [0, 1, 2] : [1, 2], rig.Driver.GetDevice(5).ValueOrThrow().All<ISwitch>().Select(s => (int)s.Endpoint));
        }
    }

    // ── Endpoints ──────────────────────────────────────────────────────────

    private static MockNode Strip(ushort id, params byte[] genericClasses) => Node(id, [CommandClasses.MultiChannel, CommandClasses.BinarySwitch, CommandClasses.Version], cc => cc switch
    {
        VersionCommandClassGet v => [new VersionCommandClassReport(v.RequestedCc, (byte)(v.RequestedCc == CommandClasses.MultiChannel ? 4 : 1))],
        MultiChannelEndPointGet => [new MultiChannelEndPointReport(false, false, (byte)genericClasses.Length, 0)],
        MultiChannelEndPointFind => [new MultiChannelEndPointFindReport(0, 0xFF, 0xFF, [.. Enumerable.Range(1, genericClasses.Length).Select(i => (byte)i)])],
        MultiChannelCapabilityGet g => [new MultiChannelCapabilityReport(g.RequestedEndpoint, false, false, new DeviceClass(0, genericClasses[g.RequestedEndpoint - 1], 1), new CommandClassList([CommandClasses.BinarySwitch], []))],
        _ => null,
    });

    [Fact]
    public async Task Endpoints_are_kept_or_removed()
    {
        // Different classes: without the option all of them look unnecessary.
        await using (var rig = await StartAsync(DeviceQuirks.None))
            Assert.Empty((await InterviewAsync(rig, Strip(5, 0x10, 0x21, 0x20))).EndpointIndexes);
        await using (var rig = await StartAsync(new DeviceQuirks { KeptEndpoints = new EndpointSet(1, 3) }))
            Assert.Equal([1, 3], (await InterviewAsync(rig, Strip(5, 0x10, 0x21, 0x20))).EndpointIndexes.Select(e => (int)e));
        await using (var rig = await StartAsync(new DeviceQuirks { RemovedEndpoints = new EndpointSet(2) }))
            Assert.Equal([1, 3], (await InterviewAsync(rig, Strip(5, 0x10, 0x10, 0x10))).EndpointIndexes.Select(e => (int)e));
        await using (var rig = await StartAsync(new DeviceQuirks { RemovedEndpoints = EndpointSet.All }))
            Assert.Empty((await InterviewAsync(rig, Strip(5, 0x10, 0x10, 0x10))).EndpointIndexes);
    }

    [Fact]
    public async Task Reports_of_the_device_go_to_the_right_endpoint()
    {
        await using var rig = await StartAsync(new DeviceQuirks { RootReportsEndpoint = 2 });
        var mock = Strip(5, 0x10, 0x10);
        var node = await InterviewAsync(rig, mock);
        mock.Send(new BinarySwitchReport(true));
        await WaitUntilAsync(() => node.GetValue(BinarySwitchCc.CurrentValue(2)) is true);
        Assert.NotEqual(true, node.GetValue(BinarySwitchCc.CurrentValue()));
    }

    [Fact]
    public void Swapped_endpoints_are_read_and_sent_the_way_the_device_has_them()
    {
        var context = new CcContext { GetQuirks = _ => new DeviceQuirks { SwapsEndpoints = true } };
        var received = Assert.IsType<MultiChannelEncapsulation>(CcRegistry.Parse(new byte[] { 0x60, 0x0D, 0x00, 0x03, 0x25, 0x03, 0xFF }, 5, context));
        Assert.Equal((3, 3), (received.Source, received.Encapsulated!.EndpointIndex));
        Assert.Equal([0x60, 0x0D, 0x03, 0x03, 0x25, 0x02], new MultiChannelEncapsulation(new BinarySwitchGet(), 3).Serialize(context).ToArray());
        Assert.Equal([0x60, 0x0D, 0x00, 0x03, 0x25, 0x02], new MultiChannelEncapsulation(new BinarySwitchGet(), 3).Serialize(new CcContext()).ToArray());
    }

    // ── Encoding and time ──────────────────────────────────────────────────

    [Fact]
    public void Old_devices_get_commands_without_the_fields_of_later_versions()
    {
        byte version = 1;
        var context = new CcContext { GetSupportedVersion = (_, _, _) => version, GetQuirks = _ => new DeviceQuirks { NeedsItsOwnVersion = true } };
        byte[] Bytes(CommandClass c, CcContext x) => c.Serialize(x).ToArray();
        Assert.Equal([0x25, 0x01, 0xFF], Bytes(new BinarySwitchSet(true), context));
        Assert.Equal([0x26, 0x01, 0x32], Bytes(new MultilevelSwitchSet(50), context));
        Assert.Equal(4, Bytes(new MultilevelSwitchStartLevelChange(CL.DeviceProtocols.Protocols.ZWave.Cc.Application.LevelChangeDirection.Up, true), context).Length);
        Assert.Equal(3, Bytes(new ProtectionSet(LocalProtectionState.Unprotected), context).Length);
        Assert.Equal(5, Bytes(new ColorSwitchSet([new(ColorComponent.Red, 1)]), context).Length);
        version = 2;
        Assert.Equal(4, Bytes(new BinarySwitchSet(true), context).Length);
        version = 1;
        Assert.Equal(4, Bytes(new BinarySwitchSet(true), new CcContext { GetSupportedVersion = (_, _, _) => 1 }).Length); // everyone else
    }

    [Fact]
    public void Clocks_and_keypads_that_break_the_rules()
    {
        var utc = new CcContext { GetQuirks = _ => new DeviceQuirks { ClockIsUtc = true } };
        Assert.False(TimeParametersCc.UsesLocalTime(utc, 5, 0));
        Assert.True(TimeParametersCc.UsesLocalTime(new CcContext(), 5, 0));

        byte[] frame = [0x6F, 0x01, 0x01, 0x02, 0x02, 0x02, 0x31, 0x80]; // "1", and a byte that is not ASCII
        Assert.IsType<UnknownCommand>(CcRegistry.Parse(frame, 5, new CcContext()));
        Assert.Equal("1", Assert.IsType<EntryControlNotification>(CcRegistry.Parse(frame, 5, new CcContext { GetQuirks = _ => new DeviceQuirks { LooseKeypadData = true } })).EventData);
    }

    [Fact]
    public async Task Slow_devices_get_more_time()
    {
        await using var rig = await StartAsync(new DeviceQuirks { ReportTimeout = TimeSpan.FromSeconds(5) });
        var mock = Node(5, [CommandClasses.BinarySwitch]);
        await InterviewAsync(rig, mock);
        mock.Handler = _ => [];
        var asked = rig.Driver.PollValueAsync(5, BinarySwitchCc.CurrentValue());
        await Task.Delay(700); // more than the 300 ms of the others
        mock.Send(new BinarySwitchReport(true));
        Assert.Equal(true, (await asked).ValueOrThrow());
    }

    // ── Parameters and firmware ────────────────────────────────────────────

    private static MockNode Configurable(ushort id, string firmware = "1.5", (ushort, ushort, ushort)? product = null) =>
        Node(id, [CommandClasses.Configuration, CommandClasses.Version], cc => cc switch
        {
            VersionCommandClassGet v => [new VersionCommandClassReport(v.RequestedCc, (byte)(v.RequestedCc == CommandClasses.Configuration ? 4 : 1))],
            ConfigurationPropertiesGet { Parameter: 0 } => [new ConfigurationPropertiesReport(0, 0, ConfigValueFormat.UnsignedInteger, nextParameter: 1)],
            ConfigurationPropertiesGet g => [new ConfigurationPropertiesReport(g.Parameter, 1, ConfigValueFormat.UnsignedInteger, 0, 10, 5, 0)],
            ConfigurationNameGet g => [new ConfigurationNameReport(g.Parameter, "Its name")],
            ConfigurationInfoGet g => [new ConfigurationInfoReport(g.Parameter, "Its text")],
            ConfigurationGet g => [new ConfigurationReport(g.Parameter, 7, 1)],
            _ => null,
        }, product, firmware);

    [Fact]
    public async Task Names_of_parameters_are_not_asked_when_the_device_cannot_take_it()
    {
        await using var rig = await StartAsync(new DeviceQuirks { NoParameterNames = true, NoParameterInfo = true });
        var mock = Configurable(5);
        var node = await InterviewAsync(rig, mock);
        Assert.Equal((0, 0), (Asked<ConfigurationNameGet>(mock), Asked<ConfigurationInfoGet>(mock)));
        Assert.Equal(7L, Convert.ToInt64(node.GetValue(ConfigurationCc.ParamValue(1))));
    }

    [Fact]
    public async Task A_known_product_is_not_asked_to_list_its_parameters_and_gets_those_of_its_firmware()
    {
        await using var rig = await DeviceHandlerTests.StartAsync();
        var old = Configurable(5, "2.0", (0x027A, 0x7000, 0xA002)); // ZEN72
        var device = Assert.IsType<CL.DeviceProtocols.Catalog.Zooz.ZEN72>((await InterviewAsync(rig, old)).Device);
        Assert.Equal(0, Asked<ConfigurationPropertiesGet>(old));
        Assert.Null(device.Settings.Find("LEDIndicatorConfirmConfigurationChange")); // since 2.20
        Assert.NotNull(device.Settings.LEDIndicatorConfirmConfigurationChange);
        Assert.Equal(7L, Convert.ToInt64(device.Settings.AutoTurnOffTimer.Value));
        Assert.Contains(rig.Driver.Nodes[5].Link!.Part.Associations, a => a.Group == 4);

        var newer = Assert.IsType<CL.DeviceProtocols.Catalog.Zooz.ZEN72>((await InterviewAsync(rig, Configurable(6, "2.20", (0x027A, 0x7000, 0xA002)))).Device);
        Assert.NotNull(newer.Settings.Find("LEDIndicatorConfirmConfigurationChange"));
    }

    [Theory]
    [InlineData("5.17", "homeseer-technologies/hs-fs100-l")]
    [InlineData("5.18", "homeseer-technologies/hs-fs100-flex")]
    public async Task Another_firmware_can_be_another_device(string firmware, string id)
    {
        await using var rig = await DeviceHandlerTests.StartAsync();
        var node = await InterviewAsync(rig, Configurable(5, firmware, (0x000C, 0x0202, 0x0001)));
        Assert.EndsWith(id.Split('/')[1], Assert.IsAssignableFrom<Device>(node.Device).Info.Id);
    }

    [Fact]
    public async Task The_firmware_is_kept_and_asked_for_when_an_old_cache_does_not_have_it()
    {
        await using var rig = await DeviceHandlerTests.StartAsync();
        var mock = Configurable(5, "2.20", (0x027A, 0x7000, 0xA002)); // ZEN72
        var node = await InterviewAsync(rig, mock);
        var restored = Assert.Single(NetworkCache.Deserialize(NetworkCache.Serialize(1, [node]), 1).ValueOrThrow());
        Assert.Equal(new Version(2, 20), DeviceTraits.Of(restored).Firmware);

        node.RemoveValue(new ValueId(CommandClasses.Version, 0, "firmwareVersions")); // as from an old cache
        Assert.Null(node.Device!.Settings.Find("LEDIndicatorConfirmConfigurationChange"));
        var found = new RecordedList<ushort>();
        await rig.Driver.ReadMissingFirmwareAsync(n => found.Add(n.Id), default);
        await rig.Driver.ReadMissingFirmwareAsync(n => found.Add(n.Id), default); // only once
        Assert.Equal([5], found.ToList());
        Assert.NotNull(node.Device!.Settings.Find("LEDIndicatorConfirmConfigurationChange"));
    }

    [Fact]
    public void Conditions_need_a_known_firmware_and_compare_numbers()
    {
        var unknown = new DeviceTraits(null, null);
        Assert.False(unknown.FirmwareAtLeast(0, 0) || unknown.FirmwareBelow(255, 0) || unknown.FirmwareIsNot(1, 0));
        var v = new DeviceTraits(null, new Version(1, 10));
        Assert.True(v.FirmwareAtLeast(1, 9) && v.FirmwareIs(1, 10) && v.FirmwareIs(1, 10, 0) && v.FirmwareBelow(1, 10, 1) && v.FirmwareIsNot(1, 1));
        Assert.True(new DeviceTraits(null, new Version(1, 10, 0)).FirmwareAtMost(1, 10));
    }

    [Fact]
    public void Allowed_values_have_gaps_and_steps()
    {
        AllowedValues[] all = [new(0), new(10, 50, 10)];
        Assert.Equal([0L, 10L, 20L, 50L], new long[] { 0, 5, 10, 15, 20, 50, 60 }.Where(n => all.Any(a => a.Contains(n))));
    }

    // ── The only commands of a brand in the database ───────────────────────

    [Fact]
    public async Task Venetian_blinds_of_Fibaro_have_a_tilt()
    {
        await using var rig = await DeviceHandlerTests.StartAsync();
        var mock = Node(5, [CommandClasses.ManufacturerProprietary, CommandClasses.MultilevelSwitch, CommandClasses.Version],
            cc => cc is ManufacturerProprietaryCommand { ManufacturerId: 0x010F } p && p.Data.Span is [0x26, 0x02, ..] ? [new ManufacturerProprietaryCommand(0x010F, new byte[] { 0x26, 0x03, 0x03, 40, 70 })] : null,
            (0x010F, 0x0303, 0x1000));
        var node = await InterviewAsync(rig, mock);
        var device = Assert.IsType<FGR223>(node.Device);
        Assert.Equal((40, 70), (node.GetValue(FibaroBlinds.Position), node.GetValue(FibaroBlinds.Tilt)));
        (await device.Functions["setTilt"].InvokeAsync(new() { ["tilt"] = 100 })).ThrowIfFailure();
        lock (mock.Delivery) lock (mock.Frames) Assert.Contains(mock.Frames, f => f.SequenceEqual(new byte[] { 0x91, 0x01, 0x0F, 0x26, 0x01, 0x01, 0x00, 99 }));
    }
}
