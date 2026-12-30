using CL.DeviceProtocols.Catalog.Tuya;
using CL.DeviceProtocols.Protocols.Zigbee;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Library;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Zigbee;

/// <summary>A whole network, with devices that answer as real ones do.</summary>
public class ZigbeeNetworkTests
{
    // ── Whose network it is ─────────────────────────────────────────────────

    [Fact]
    public async Task An_empty_stick_gets_a_network_and_its_key_is_saved_first()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var made = rig.Radio.Formed!;
        Assert.Equal((ZigbeeNetwork.DefaultChannel, 0u), (made.Channel, made.FrameCounter));
        Assert.NotEqual(new byte[16], made.NetworkKey);
        var saved = CL.DeviceProtocols.Protocols.Zigbee.Adapters.CoordinatorBackup.Read(File.ReadAllText(Path.Combine(rig.Folder, ZigbeeNetwork.BackupFileName))).ValueOrThrow();
        Assert.True(saved.IsSameNetwork(made));
        Assert.DoesNotContain(Convert.ToHexString(made.NetworkKey), rig.Log.All, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_network_in_the_stick_is_kept()
    {
        await using var rig = await new ZigbeeRig { Radio = new() { Holds = new(0x1A62, new(0xDDDD), 20), Key = [.. Enumerable.Range(1, 16).Select(i => (byte)i)] } }.StartAsync();
        Assert.Null(rig.Radio.Formed);
        Assert.Equal(1, rig.Radio.Resumed);
        Assert.Contains("channel 20", rig.Network.Health().Message);
    }

    [Fact]
    public async Task Another_network_in_the_stick_is_never_replaced_by_itself()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        await rig.Network.StopAsync();
        rig.Radio = new SimulatedRadio { Holds = new(0x9999, new(0x9999), 25) };
        var again = await rig.TryStartAsync();
        Assert.Equal(ZigbeeErrors.OtherNetwork, again.Error!.Code);
        Assert.Null(rig.Radio.Formed);
        Assert.Equal(0, rig.Radio.Resumed);
    }

    [Fact]
    public async Task An_empty_stick_takes_over_and_the_devices_are_told_the_new_address()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var key = rig.Radio.Formed!.NetworkKey;
        var bulb = ZigbeeRig.ColorBulb();
        await rig.AddAsync(bulb);
        await rig.Network.StopAsync();
        bulb.Bound.Clear();
        rig.Radio = new SimulatedRadio { Self = new IeeeAddress(0x00124B0000000002) };
        rig.Radio.Put(bulb);
        await rig.StartAsync();
        Assert.Equal(key, rig.Radio.Formed!.NetworkKey);
        await ZigbeeRig.Until(() => { lock (bulb.Bound) return bulb.Bound.Contains((1, 6)); });
        Assert.Equal("Acme Bulb", Assert.Single(rig.Network.Devices).Name);
    }

    [Fact]
    public async Task Devices_are_known_again_after_a_restart()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var climate = ZigbeeRig.Climate();
        var device = await rig.AddAsync(climate);
        (await device.RenameAsync("Greenhouse")).ThrowIfFailure();
        await rig.Network.StopAsync();
        climate.CanHear = false;
        var old = rig.Radio;
        rig.Radio = new SimulatedRadio { Holds = old.Holds, Key = old.Key };
        rig.Radio.Put(climate);
        await rig.StartAsync();
        var again = Assert.Single(rig.Network.Devices);
        Assert.Equal(("Greenhouse", true, 21.5), (again.Name, again.IsReady, again.State(StateNames.Temperature)!.Number));
    }

    [Fact]
    public async Task A_stick_that_was_pulled_is_looked_for()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var old = rig.Radio;
        rig.Radio = new SimulatedRadio { Holds = old.Holds, Key = old.Key };
        old.Pull();
        Assert.False(rig.Network.IsConnected);
        await ZigbeeRig.Until(() => rig.Network.IsConnected);
    }

    // ── Devices nobody knows ────────────────────────────────────────────────

    [Fact]
    public async Task A_join_during_cancellation_still_closes_the_window()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        using var stop = new CancellationTokenSource();
        var bulb = ZigbeeRig.ColorBulb();
        rig.Radio.OnPermit = () =>
        {
            rig.Radio.Join(bulb);
            stop.Cancel();
        };

        var added = await rig.Network.AddDeviceAsync(cancellationToken: stop.Token);

        Assert.Equal(bulb.Address.ToString(), added.ValueOrThrow().Device.Address);
        Assert.Equal((byte)0, rig.Radio.Permits[^1]);
    }

    [Fact]
    public async Task Joining_is_closed_before_reporting_the_new_device()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        byte? permitAtJoin = null;
        var adding = rig.Network.AddDeviceAsync(new()
        {
            Progress = stage =>
            {
                if (stage == AddDeviceStage.Joining) permitAtJoin = rig.Radio.Permits[^1];
            }
        });
        await ZigbeeRig.Until(() => { lock (rig.Radio.Permits) return rig.Radio.Permits.LastOrDefault() > 0; });
        rig.Radio.Join(ZigbeeRig.ColorBulb());
        (await adding).ValueOrThrow();
        Assert.Equal((byte)0, permitAtJoin);
    }

    [Fact]
    public async Task A_colour_bulb_can_do_what_it_says()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var bulb = ZigbeeRig.ColorBulb();
        var device = await rig.AddAsync(bulb);
        Assert.Equal(("Acme Bulb", PowerSource.Mains, false), (device.Name, device.Power, device.IsSleeping));
        Assert.Equal([0, 254], rig.Radio.Permits.Order().Select(p => (int)p).Distinct());
        var names = device.Functions.Select(f => f.Name).ToList();
        Assert.Superset(new HashSet<string> { "turnOn", "turnOff", "setLevel", "setColor", "setColorTemperature", "identify" }, names.ToHashSet());
        Assert.Equal((false, 0, 2703.0), (device.State(StateNames.On)!.Flag, (int)device.State(StateNames.Level)!.Number!, device.State(StateNames.ColorTemperature)!.Number));

        (await device.RunAsync("setLevel", new() { ["level"] = 50 })).ThrowIfFailure();
        var sent = bulb.Received.Last(r => r.Cluster == 8);
        Assert.Equal((4, "7F0000"), (sent.Frame.Header.Command, Convert.ToHexString(sent.Frame.Payload)));
        Assert.Equal((true, 50.0), (device.State(StateNames.On)!.Flag, device.State(StateNames.Level)!.Number));

        (await device.RunAsync("setColor", new() { ["color"] = "ff0000" })).ThrowIfFailure();
        Assert.Equal(("ff0000", null), (device.State(StateNames.Color)!.Value, device.State(StateNames.ColorTemperature)!.Value));
        (await device.RunAsync("setColorTemperature", new() { ["kelvin"] = 4000 })).ThrowIfFailure();
        Assert.Equal((null, 4000.0), (device.State(StateNames.Color)!.Value, device.State(StateNames.ColorTemperature)!.Number));
        Assert.True((await device.RunAsync("setColor", new() { ["color"] = "red" })).IsFailure);

        var power = device.Settings["StateAfterPowerFailure"];
        Assert.Equal("As before", power.Text);
        (await power.SetAsync("Off")).ThrowIfFailure();
        Assert.Equal(0L, bulb[1, 6, 0x4003]);
        Assert.True((await power.SetAsync(7)).IsFailure);
    }

    [Fact]
    public async Task Reports_become_states()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var climate = ZigbeeRig.Climate();
        var device = await rig.AddAsync(climate);
        Assert.Equal((21.5, 48.3, 90.0), (device.State("temperature")!.Number, device.State("humidity")!.Number, device.State("battery")!.Number));
        Assert.All(device.States, s => Assert.Equal(0, s.Endpoint));
        Assert.Contains(((byte)1, (ushort)0x0402, (ushort)0), climate.Reports);
        climate.Report(1, 0x0402, 0, -310L);
        await ZigbeeRig.Until(() => { lock (rig.States) return rig.States.Any(s => s.State is { Name: "temperature", Number: -3.1 }); });
        climate.Report(1, 0x0402, 0, null);
        await ZigbeeRig.Until(() => device.State("temperature")!.Value is null);
    }

    [Fact]
    public async Task A_door_sensor_is_enrolled_and_speaks_in_its_own_way()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var door = ZigbeeRig.DoorSensor();
        var device = await rig.AddAsync(door);
        Assert.Equal(SimulatedRadio.Address, door[1, 0x0500, 0x10]);
        Assert.False(device.State(StateNames.Door)!.Flag);
        // Status Change Notification: alarm 1, tampering and the battery.
        door.Send(1, 0x0500, new ZclFrame(new(false, 0, 9) { FromServer = true }, [0x0D, 0x00, 0x00, 0x17, 0x00, 0x00]));
        await ZigbeeRig.Until(() => device.State(StateNames.Door)!.Flag == true);
        Assert.True(device.State(StateNames.Tamper)!.Flag);
        Assert.True(device.State(StateNames.BatteryLow)!.Flag);
        // It waits for a confirmation, and gets one.
        await ZigbeeRig.Until(() => { lock (door.Received) return door.Received.Any(r => r.Cluster == 0x0500 && r.Frame.Header is { IsGeneral: true, Command: 0x0B, Sequence: 9 }); });
    }

    [Fact]
    public async Task A_remote_has_buttons()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var remote = ZigbeeRig.Remote();
        var device = await rig.AddAsync(remote);
        Assert.Contains(((byte)1, (ushort)6), remote.Bound);
        Assert.Equal(["On/off", "Brighter", "Darker", "Left", "Right"], device.As<IButtons>()!.Buttons.Select(b => b.Label));
        remote.Press(1, 6, 2, sequence: 7);
        remote.Press(1, 6, 2, sequence: 7); // the same press, sent twice
        remote.Press(1, 8, 5, [0, 83]);
        remote.Press(1, 8, 7);
        remote.Press(1, 5, 7, [0x00, 0x01, 0x0D, 0x00], 0x117C);
        await ZigbeeRig.Until(() => { lock (rig.Buttons) return rig.Buttons.Count >= 4; });
        await Task.Delay(50);
        Assert.Equal([("On/off", ButtonAction.Pressed), ("Brighter", ButtonAction.Held), ("Brighter", ButtonAction.Released), ("Right", ButtonAction.Pressed)], rig.Buttons.Select(b => (b.Button.Label, b.Action)));
    }

    [Fact]
    public async Task A_plug_with_two_outlets_and_a_meter()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var strip = ZigbeeRig.Make(NodeKind.Router).Named("Acme", "Strip").Endpoint(1, 0x0051, [0, 6, 0x0702, 0x0B04]).Endpoint(2, 0x0051, [6])
            .Has(1, 6, 0, ZclType.Boolean, true).Has(2, 6, 0, ZclType.Boolean, false).Has(1, 0x0702, 0, ZclType.UInt48, 1234L).Has(1, 0x0702, 0x0301, ZclType.UInt24, 1L).Has(1, 0x0702, 0x0302, ZclType.UInt24, 100L)
            .Has(1, 0x0B04, 0x050B, ZclType.Int16, 1505L).Has(1, 0x0B04, 0x0604, ZclType.UInt16, 1L).Has(1, 0x0B04, 0x0605, ZclType.UInt16, 10L);
        var device = await rig.AddAsync(strip);
        Assert.Equal((true, false), (device.State(StateNames.On, 1)!.Flag, device.State(StateNames.On, 2)!.Flag));
        Assert.Equal((12.34, 150.5), (device.As<IMeter>()!.Energy, device.As<IMeter>()!.Power));
        (await device.RunAsync("turnOn", new() { ["endpoint"] = 2 })).ThrowIfFailure();
        Assert.Equal(true, strip[2, 6, 0]);
        Assert.DoesNotContain(device.Functions, f => f.Name == "setLevel");
    }

    [Fact]
    public async Task A_thermostat_a_cover_and_a_lock()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var valve = ZigbeeRig.Make(NodeKind.EndDevice).Named("Acme", "Valve", 3).Endpoint(1, 0x0301, [0, 1, 0x0201]).Has(1, 0x0201, 0, ZclType.Int16, 1980L).Has(1, 0x0201, 0x12, ZclType.Int16, 2100L).Has(1, 0x0201, 0x1C, ZclType.Enum8, 4L)
            .Has(1, 0x0201, 0x15, ZclType.Int16, 500L).Has(1, 0x0201, 0x16, ZclType.Int16, 3000L).Has(1, 0x0201, 0x1B, ZclType.Enum8, 2L);
        var t = (await rig.AddAsync(valve)).As<IThermostat>()!;
        Assert.Equal((19.8, 21.0, 5.0, 30.0, 4L), (t.Temperature, t.TargetTemperature, t.Min, t.Max, t.Mode));
        (await t.SetTemperatureAsync(22.5)).ThrowIfFailure();
        Assert.Equal(2250L, valve[1, 0x0201, 0x12]);
        Assert.True((await t.SetTemperatureAsync(31)).IsFailure);
        Assert.True((await t.SetModeAsync(3)).IsFailure);

        var blind = ZigbeeRig.Make(NodeKind.Router).Named("Acme", "Blind").Endpoint(1, 0x0202, [0, 0x0102]).Has(1, 0x0102, 8, ZclType.UInt8, 100L);
        var c = (await rig.AddAsync(blind)).As<ICover>()!;
        Assert.Equal(0, c.Position); // 100 is closed for Zigbee
        (await c.SetPositionAsync(30)).ThrowIfFailure();
        Assert.Equal((5, "46"), (blind.Received[^1].Frame.Header.Command, Convert.ToHexString(blind.Received[^1].Frame.Payload)));

        var door = ZigbeeRig.Make(NodeKind.EndDevice).Named("Acme", "Lock", 3).Endpoint(1, 0x000A, [0, 1, 0x0101]).Has(1, 0x0101, 0, ZclType.Enum8, 2L);
        door.OnCommand = (e, cluster, f) =>
        {
            if (cluster != 0x0101) return false;
            door.Send(e, cluster, new ZclFrame(new(false, f.Header.Command, f.Header.Sequence) { FromServer = true, NoDefaultResponse = true }, [0]));
            door.Report(1, 0x0101, 0, f.Header.Command == 0 ? 1L : 2L);
            return true;
        };
        var l = (await rig.AddAsync(door)).As<ILock>()!;
        Assert.False(l.IsLocked);
        (await l.LockAsync()).ThrowIfFailure();
        await ZigbeeRig.Until(() => l.IsLocked == true);
    }

    // ── Products of the catalogue ───────────────────────────────────────────

    private static ZclFrame Tuya(byte command, string datapoints) => new(new(false, command, 5) { FromServer = true }, Convert.FromHexString("0001" + datapoints.Replace(" ", "")));

    [Fact]
    public async Task A_tuya_thermostat_speaks_in_data_points()
    {
        await using var rig = await new ZigbeeRig { Catalog = CL.DeviceProtocols.Catalog.Catalog.All }.StartAsync();
        var valve = ZigbeeRig.Make(NodeKind.EndDevice, 4098).Named("_TZE200_p3dbf6qs", "TS0601", 3).Endpoint(1, 0x0051, [0, 4, 5, 0xEF00], [0x0A, 0x19]);
        var device = await rig.AddAsync(valve);
        Assert.Equal(("avatto/me167-1", "zigbee-herdsman-converters"), (device.Info.Id, device.Info.Source!.Name));
        // Target 21.5, measured 19.8, mode heat, all in one message.
        valve.Send(1, 0xEF00, Tuya(2, "04 02 0004 000000D7  05 02 0004 000000C6  02 04 0001 01"));
        var t = device.As<IThermostat>()!;
        await ZigbeeRig.Until(() => t.TargetTemperature == 21.5 && t.Temperature == 19.8);
        valve.Received.Clear();
        (await device.RunAsync("setTemperature", new() { ["temperature"] = 18.5 })).ThrowIfFailure();
        Assert.Equal("04020004000000B9", Convert.ToHexString(Assert.Single(valve.Received, r => r.Cluster == 0xEF00).Frame.Payload[2..]));
        Assert.Equal(18.5, device.State(StateNames.TargetTemperature)!.Number);
        (await device.Settings["ChildLock"].SetAsync(1)).ThrowIfFailure();
        Assert.Equal("0701000101", Convert.ToHexString(valve.Received.Last(r => r.Cluster == 0xEF00).Frame.Payload[2..]));
    }

    [Fact]
    public async Task A_xiaomi_sensor_tells_its_battery_in_a_text()
    {
        await using var rig = await new ZigbeeRig { Catalog = CL.DeviceProtocols.Catalog.Catalog.All }.StartAsync();
        var sensor = ZigbeeRig.Make(NodeKind.EndDevice, 0x115F).Named("LUMI", "lumi.weather", 3).Endpoint(1, 0x5F01, [0, 3, 0x0402, 0x0403, 0x0405, 0xFFFF], [0, 4, 0xFFFF])
            .Has(1, 0x0402, 0, ZclType.Int16, 2310L).Has(1, 0x0405, 0, ZclType.UInt16, 4120L).Has(1, 0x0403, 0, ZclType.Int16, 1013L);
        var device = await rig.AddAsync(sensor);
        Assert.Equal("aqara/wsdcgq11lm", device.Info.Id);
        Assert.Equal((23.1, 41.2, 1013.0), (device.State("temperature")!.Number, device.State("humidity")!.Number, device.State("pressure")!.Number));
        // 0xFF01, "a text": the battery has 2.95 V, and it lost its power 4 times.
        sensor.Send(1, 0, new ZclFrame(new(true, 0x0A, 9) { FromServer = true, Manufacturer = 0x115F, NoDefaultResponse = true }, Convert.FromHexString("01FF" + "42" + "08" + "0121860B" + "05210500")));
        await ZigbeeRig.Until(() => device.State(StateNames.Battery)!.Number == 67, $"{device.State(StateNames.Battery)}");
        Assert.Equal(4.0, device.State("powerOutageCount")!.Number);
    }

    [Fact]
    public async Task A_xiaomi_button_says_how_it_was_pressed()
    {
        await using var rig = await new ZigbeeRig { Catalog = CL.DeviceProtocols.Catalog.Catalog.All }.StartAsync();
        var button = ZigbeeRig.Make(NodeKind.EndDevice, 0x115F).Named("LUMI", "lumi.remote.b1acn01", 3).Endpoint(1, 0x0104, [0, 3, 0x12], [0, 3, 4, 5]).Has(1, 0x12, 0x55, ZclType.UInt16, 0L);
        var device = await rig.AddAsync(button);
        foreach (var how in new[] { 1L, 2L, 0L, 255L }) button.Report(1, 0x12, 0x55, how);
        await ZigbeeRig.Until(() => { lock (rig.Buttons) return rig.Buttons.Count == 4; });
        Assert.Equal([(ButtonAction.Pressed, 1), (ButtonAction.Pressed, 2), (ButtonAction.Held, 0), (ButtonAction.Released, 0)], rig.Buttons.Select(b => (b.Action, b.Presses)));
        Assert.Single(device.As<IButtons>()!.Buttons);
    }

    [Fact]
    public async Task Settings_of_a_manufacturer_carry_its_number()
    {
        await using var rig = await new ZigbeeRig { Catalog = CL.DeviceProtocols.Catalog.Catalog.All }.StartAsync();
        var sw = ZigbeeRig.Make(NodeKind.Router, 0x115F).Named("LUMI", "lumi.switch.n1aeu1").Endpoint(1, 0x0100, [0, 3, 4, 5, 6, 0x12, 0xFCC0]).Has(1, 6, 0, ZclType.Boolean, true)
            .Has(1, 0xFCC0, 0x0201, ZclType.Boolean, false).Has(1, 0xFCC0, 9, ZclType.UInt8, 0L);
        var device = await rig.AddAsync(sw);
        Assert.Equal("aqara/ws-euk03", device.Info.Id);
        var memory = device.Settings["PowerOutageMemory"];
        Assert.Equal("Off", memory.Text);
        sw.Received.Clear();
        (await memory.SetAsync("On")).ThrowIfFailure();
        Assert.Equal((ushort)0x115F, Assert.Single(sw.Received).Frame.Header.Manufacturer);
        Assert.Equal(true, sw[1, 0xFCC0, 0x0201]);
    }

    // ── Devices that sleep, and those that are gone ─────────────────────────

    [Fact]
    public async Task What_is_for_a_sleeping_device_waits_and_only_the_last_one_counts()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var valve = ZigbeeRig.Make(NodeKind.EndDevice).Named("Acme", "Valve", 3).Endpoint(1, 0x0301, [0, 1, 0x0201]).Has(1, 0x0201, 0, ZclType.Int16, 1980L).Has(1, 0x0201, 0x12, ZclType.Int16, 2100L);
        var device = await rig.AddAsync(valve);
        valve.CanHear = false;
        await Task.Delay(2100); // it is taken to listen for a moment after it said something
        var first = await device.RunAsync("setTemperature", new() { ["temperature"] = 18 });
        Assert.True(first.ValueOrThrow().IsQueued);
        var second = await device.RunAsync("setTemperature", new() { ["temperature"] = 19 });
        Assert.True(second.ValueOrThrow().IsQueued);
        await Task.Delay(100);
        Assert.Equal(2100L, valve[1, 0x0201, 0x12]);
        valve.Received.Clear();
        valve.CanHear = true;
        valve.Report(1, 0x0201, 0, 2000L);
        await ZigbeeRig.Until(() => Equals(valve[1, 0x0201, 0x12], 1900L), rig.Log.All);
        await Task.Delay(100);
        Assert.Single(valve.Received, r => r.Frame.Header is { IsGeneral: true, Command: (byte)ZclGeneral.WriteAttributes });
        Assert.True(device.IsOnline);
    }

    [Fact]
    public async Task A_lamp_without_power_is_offline_until_it_comes_back()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var bulb = ZigbeeRig.ColorBulb();
        var device = await rig.AddAsync(bulb);
        bulb.CanHear = false;
        Assert.Equal(DeviceProtocolsErrors.Unreachable, (await device.RunAsync("turnOn")).Error!.Code);
        Assert.True(device.IsOnline); // once can be chance
        await device.RunAsync("turnOn");
        Assert.False(device.IsOnline);
        bulb.CanHear = true;
        bulb.Has(1, 6, 0, ZclType.Boolean, true);
        bulb.Node = (ushort)(bulb.Node + 0x2000); // and with a new short address
        rig.Radio.Put(bulb);
        rig.Radio.Tell(new CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZdoMessage(bulb.Node, ZdoClusters.DeviceAnnounce, new ZigbeeWriter().UInt16(bulb.Node).Ieee(bulb.Address).Byte(0x8E).ToArray()));
        await ZigbeeRig.Until(() => device.IsOnline && device.State(StateNames.On)!.Flag == true);
        (await device.RunAsync("turnOff")).ThrowIfFailure();
        Assert.Equal(false, bulb[1, 6, 0]);
    }

    [Fact]
    public async Task Devices_leave_and_are_replaced()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var bulb = ZigbeeRig.ColorBulb();
        var device = await rig.AddAsync(bulb);
        (await device.RenameAsync("Lamp")).ThrowIfFailure();
        Assert.True((await rig.Network.RemoveDeadDeviceAsync(device)).IsFailure);
        var other = ZigbeeRig.ColorBulb();
        bulb.CanHear = false;
        await device.RunAsync("turnOn");
        await device.RunAsync("turnOn");
        var replacing = rig.Network.ReplaceDeviceAsync(device);
        await ZigbeeRig.Until(() => rig.Radio.Permits[^1] > 0);
        rig.Radio.Join(other);
        Assert.Equal(("Lamp", other.Address.ToString()), ((await replacing).ValueOrThrow().Device.Name, Assert.Single(rig.Network.Devices).Address));

        var removing = rig.Network.RemoveDeviceAsync(TimeSpan.FromSeconds(5));
        rig.Radio.Leave(other);
        Assert.Equal("Lamp", (await removing).ValueOrThrow());
        Assert.Empty(rig.Network.Devices);
        Assert.Equal(DeviceProtocolsErrors.Timeout, (await rig.Network.RemoveDeviceAsync(TimeSpan.FromMilliseconds(50))).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Timeout, (await rig.Network.AddDeviceAsync(new() { Timeout = TimeSpan.FromMilliseconds(50) })).Error!.Code);
        Assert.Equal(0, rig.Radio.Permits[^1]);
    }

    [Fact]
    public async Task Answers_to_what_devices_ask()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var climate = ZigbeeRig.Climate();
        await rig.AddAsync(climate);
        climate.Send(1, 0x000A, new ZclFrame(new(true, 0, 77), [0x00, 0x00, 0x34, 0x12]));
        await ZigbeeRig.Until(() => { lock (climate.Received) return climate.Received.Any(r => r.Cluster == 0x0A); });
        var answer = climate.Received.Last(r => r.Cluster == 0x0A).Frame;
        Assert.True(answer.Header is { Sequence: 77, Command: 1, FromServer: true });
        var values = ZclPayloads.ReadAttributes(answer.Payload, ZclGeneral.ReadAttributesResponse, ZclClusters.GenTime, null, out _);
        Assert.InRange((long)values[0].Value! - (long)(DateTimeOffset.UtcNow - new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalSeconds, -5, 5);
        Assert.Equal(ZclStatus.UnsupportedAttribute, values[1].Status);
    }

    [Fact]
    public async Task The_channel_moves_and_groups_are_made()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        (await rig.Network.ChangeChannelAsync(25)).ThrowIfFailure();
        Assert.Equal(25, rig.Radio.Holds!.Channel);
        Assert.True((await rig.Network.ChangeChannelAsync(27)).IsFailure);
        var bulb = ZigbeeRig.ColorBulb();
        bulb.OnCommand = (e, c, f) => { if (c != 4) return false; bulb.Send(e, c, new ZclFrame(new(false, 0, f.Header.Sequence) { FromServer = true, NoDefaultResponse = true }, [0, .. f.Payload[..2]])); return true; };
        var device = await rig.AddAsync(bulb);
        Assert.Empty((await rig.Network.SetGroupAsync(5, [device])).ValueOrThrow());
        Assert.True(rig.Network.GetMap().ValueOrThrow().Nodes.Count == 2);
        Assert.Equal((5, 5), ((await rig.Network.TestLinkAsync(device)).ValueOrThrow().Received, 5));
    }

    [Fact]
    public async Task Tuya_datapoints_are_set_and_heard()
    {
        await using var rig = await new ZigbeeRig().StartAsync();
        var plug = ZigbeeRig.Make(NodeKind.Router, 4098).Named("_TZE200_abc", "TS0601").Endpoint(1, 0x0051, [0, 4, 5, 0xEF00]);
        var device = await rig.AddAsync(plug);
        var node = rig.Network.Driver!.Nodes.Single();
        plug.Received.Clear();
        (await new TuyaDatapoint(16, TuyaType.Number).WriteAsync(rig.Network.Driver, node, 215, default)).ThrowIfFailure();
        var frame = Assert.Single(plug.Received, r => r.Cluster == 0xEF00).Frame;
        Assert.Equal((0, "10020004000000D7"), (frame.Header.Command, Convert.ToHexString(frame.Payload[2..])));
        plug.Send(1, 0xEF00, new ZclFrame(new(false, 2, 5) { FromServer = true }, Convert.FromHexString("0001" + "01010001" + "01" + "1802000400000 0FF".Replace(" ", ""))));
        await ZigbeeRig.Until(() => node.Value(new CL.DeviceProtocols.Protocols.Zigbee.Driver.ValueKey(1, 0xEF00, 1))?.Value is true);
        Assert.Equal(255L, node.Value(new CL.DeviceProtocols.Protocols.Zigbee.Driver.ValueKey(1, 0xEF00, 24))!.Value);
        // It wants to know the time.
        plug.Send(1, 0xEF00, new ZclFrame(new(false, 0x24, 6) { FromServer = true }, [0x01, 0x00]));
        await ZigbeeRig.Until(() => { lock (plug.Received) return plug.Received.Any(r => r.Cluster == 0xEF00 && r.Frame.Header is { IsGeneral: false, Command: 0x24 } && r.Frame.Payload.Length == 10); });
        Assert.NotNull(device);
    }
}
