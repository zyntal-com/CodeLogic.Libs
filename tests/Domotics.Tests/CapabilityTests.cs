using CL.Domotics.Protocols.ZWave;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Cc.Encapsulation;
using CL.Domotics.Protocols.ZWave.Cc.Management;
using CL.Domotics.Protocols.ZWave.Cc.Specialized;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices;
using CL.Domotics.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;
using Domotics.Tests.Mocks;
using static Domotics.Tests.DeviceHandlerTests;

namespace Domotics.Tests;

/// <summary>What devices can do, as contracts and as functions that are the same for every device.</summary>
public class CapabilityTests
{
    /// <summary>A node as after its interview; what is sent to it goes to the mock.</summary>
    private static (Device Device, ZWaveNode Node, MockNode Mock) Add(Rig rig, ushort id, DeviceClass deviceClass, params CommandClasses[] ccs)
    {
        var mock = rig.Network.Add(new MockNode(id) { Handler = _ => [] });
        var node = rig.Driver.GetOrAddNode(id);
        node.DeviceClass = deviceClass;
        node.Status = NodeStatus.Alive;
        foreach (var cc in ccs) node.SetCc(cc, new CcSupport(true, Version: 1));
        foreach (var c in SecurityClasses.Order) node.SetSecurityClass(c, false);
        node.InterviewStage = InterviewStage.Complete;
        return (rig.Driver.GetDevice(id).ValueOrThrow(), node, mock);
    }

    private static readonly DeviceClass Any = new(0x04, 0x10, 0x01);

    // The mock acknowledges a command before it reads it, and holds Delivery until it has.
    private static T? Last<T>(MockNode mock) where T : CommandClass
    {
        lock (mock.Delivery) lock (mock.Received) return mock.Received.OfType<T>().LastOrDefault();
    }

    [Fact]
    public async Task Switches_and_dimmers()
    {
        await using var rig = await StartAsync();
        var (device, node, mock) = Add(rig, 5, Any, CommandClasses.BinarySwitch);
        var s = device.As<ISwitch>()!;
        Assert.Null(s.IsOn);
        Assert.Null(device.As<IDimmer>());
        Assert.Null(device.As<ILock>());
        (await s.TurnOnAsync()).ThrowIfFailure();
        Assert.True(Last<BinarySwitchSet>(mock)!.TargetValue);
        node.SetValue(BinarySwitchCc.CurrentValue(), true);
        Assert.True(s.IsOn);

        var (lamp, lampNode, lampMock) = Add(rig, 6, new DeviceClass(0x04, 0x11, 0x01), CommandClasses.MultilevelSwitch);
        var d = lamp.As<IDimmer>()!;
        Assert.NotNull(lamp.As<ISwitch>()); // a dimmer is a switch as well
        (await d.SetLevelAsync(100, TimeSpan.FromSeconds(2))).ThrowIfFailure();
        Assert.Equal((99, (byte)2), ((int)Last<MultilevelSwitchSet>(lampMock)!.TargetValue, Last<MultilevelSwitchSet>(lampMock)!.Duration!.Value.Encode()));
        (await d.TurnOnAsync()).ThrowIfFailure();
        Assert.Equal(255, Last<MultilevelSwitchSet>(lampMock)!.TargetValue);
        Assert.True((await d.SetLevelAsync(101)).IsFailure);
        lampNode.SetValue(MultilevelSwitchCc.CurrentValue(), 99);
        Assert.Equal((100, true), (d.Level, d.IsOn));
    }

    [Fact]
    public async Task Functions_have_the_same_names_for_every_device()
    {
        await using var rig = await StartAsync();
        var (lamp, _, mock) = Add(rig, 6, new DeviceClass(0x04, 0x11, 0x01), CommandClasses.MultilevelSwitch);
        Assert.Equal(["turnOn", "turnOff", "setLevel"], lamp.Functions.Select(f => f.Name));
        Assert.Equal(3, lamp.Functions.Count);
        Assert.Equal("The brightness is set.", (await lamp.Functions["setlevel"].InvokeAsync(new() { ["level"] = 40 })).ValueOrThrow().Message);
        Assert.Equal(40, Last<MultilevelSwitchSet>(mock)!.TargetValue);
        Assert.Contains("between 0 and 100", (await lamp.Functions["setLevel"].InvokeAsync(new() { ["level"] = 400 })).Error!.Message);
    }

    [Fact]
    public async Task A_power_strip_has_its_outlets()
    {
        await using var rig = await StartAsync();
        var (strip, node, mock) = Add(rig, 7, Any, CommandClasses.BinarySwitch, CommandClasses.MultiChannel);
        node.UpdateCc(CommandClasses.MultiChannel, s => s with { Version = 4 });
        foreach (byte ep in new byte[] { 1, 2 }) node.SetCc(CommandClasses.BinarySwitch, new CcSupport(true, Version: 1), ep);

        Assert.Equal([1, 2], strip.All<ISwitch>().Select(s => (int)s.Endpoint));
        Assert.Equal(0, strip.As<ISwitch>()!.Endpoint); // the device itself is there when asked for
        (await strip.As<ISwitch>(2)!.TurnOnAsync()).ThrowIfFailure();
        lock (mock.Delivery) lock (mock.Frames) Assert.Equal((byte)2, mock.Frames.Last(f => f[0] == (byte)CommandClasses.MultiChannel)[3]);

        var turnOff = strip.Functions["turnOff"];
        Assert.Equal(new Dictionary<long, string> { [1] = "Output 1", [2] = "Output 2" }, Assert.Single(turnOff.Arguments).Options);
        (await turnOff.InvokeAsync(new() { ["endpoint"] = 2 })).ThrowIfFailure();
        lock (mock.Delivery) lock (mock.Frames) Assert.Equal([0x60, 0x0D, 0x00, 0x02, 0x25, 0x01, 0x00], mock.Frames.Last(f => f[0] == (byte)CommandClasses.MultiChannel)[..7]);
        Assert.True((await turnOff.InvokeAsync(new() { ["endpoint"] = 3 })).IsFailure);
    }

    [Fact]
    public async Task Covers_of_every_kind()
    {
        await using var rig = await StartAsync();
        // A motor with Multilevel Switch.
        var (blind, blindNode, blindMock) = Add(rig, 8, new DeviceClass(0x04, 0x11, 0x06), CommandClasses.MultilevelSwitch);
        Assert.Null(blind.As<IDimmer>());
        var c = blind.As<ICover>()!;
        (await c.OpenAsync()).ThrowIfFailure();
        Assert.Equal(99, Last<MultilevelSwitchSet>(blindMock)!.TargetValue);
        (await c.StopAsync()).ThrowIfFailure();
        Assert.NotNull(Last<MultilevelSwitchStopLevelChange>(blindMock));
        blindNode.SetValue(MultilevelSwitchCc.CurrentValue(), 0);
        Assert.Equal(0, c.Position);
        Assert.Equal(["open", "close", "stop", "setPosition"], blind.Functions.Select(f => f.Name));

        // Window Covering: the bottom edge, not the slats.
        var (curtain, curtainNode, curtainMock) = Add(rig, 9, Any, CommandClasses.WindowCovering);
        Assert.Null(curtain.As<ICover>()); // its parameters are not known yet
        curtainNode.SetValue(WindowCoveringCc.SupportedParameters(), new[] { 13, 23 });
        (await curtain.As<ICover>()!.SetPositionAsync(50)).ThrowIfFailure();
        Assert.Equal((13, 50), (Last<WindowCoveringSet>(curtainMock)!.TargetValues[0].Parameter, Last<WindowCoveringSet>(curtainMock)!.TargetValues[0].Value));
        curtainNode.SetValue(WindowCoveringCc.SupportedParameters(), new[] { 12 });
        Assert.True((await curtain.As<ICover>()!.SetPositionAsync(50)).IsFailure);
        (await curtain.As<ICover>()!.CloseAsync()).ThrowIfFailure();
        Assert.NotNull(Last<WindowCoveringStartLevelChange>(curtainMock));

        // A garage door.
        var (door, _, doorMock) = Add(rig, 10, Any, CommandClasses.BarrierOperator);
        (await door.As<ICover>()!.OpenAsync()).ThrowIfFailure();
        Assert.NotNull(Last<BarrierOperatorSet>(doorMock));
        Assert.Equal(ZWaveErrors.NotSupported, (await door.As<ICover>()!.SetPositionAsync(50)).Error!.Code);
        Assert.Equal(ZWaveErrors.NotSupported, (await door.As<ICover>()!.StopAsync()).Error!.Code);
    }

    [Fact]
    public async Task Thermostats_set_the_temperature_of_their_mode()
    {
        await using var rig = await StartAsync();
        var (device, node, mock) = Add(rig, 11, Any, CommandClasses.ThermostatSetpoint, CommandClasses.ThermostatMode, CommandClasses.MultilevelSensor);
        node.SetValue(ThermostatSetpointCc.Setpoint(1), 20.5);
        node.SetValue(ThermostatSetpointCc.Setpoint(2), 25.0);
        node.SetMetadata(ThermostatSetpointCc.Setpoint(1), new ValueMetadata { Min = 5, Max = 30, Unit = "°C" });
        node.SetMetadata(ThermostatModeCc.Mode(), new ValueMetadata { States = new Dictionary<long, string> { [0] = "Off", [1] = "Heat", [2] = "Cool" } });
        node.SetValue(ThermostatModeCc.Mode(), 1);
        node.SetValue(MultilevelSensorCc.SensorValue(1), 19.5);

        var t = device.As<IThermostat>()!;
        Assert.Equal((19.5, 20.5, "°C", 5d, 30d, 1L), (t.Temperature, t.TargetTemperature, t.Unit, t.Min, t.Max, t.Mode));
        (await t.SetTemperatureAsync(22)).ThrowIfFailure();
        Assert.Equal((1, 22d), (Last<ThermostatSetpointSet>(mock)!.SetpointType, Last<ThermostatSetpointSet>(mock)!.SetpointValue));
        Assert.Contains("between 5 and 30", (await t.SetTemperatureAsync(35)).Error!.Message);
        (await device.Functions["setMode"].InvokeAsync(new() { ["mode"] = 2 })).ThrowIfFailure();
        Assert.Equal(2, Last<ThermostatModeSet>(mock)!.Mode);
        Assert.Contains("2 (Cool)", (await device.Functions["setMode"].InvokeAsync(new() { ["mode"] = 9 })).Error!.Message);
        node.SetValue(ThermostatModeCc.Mode(), 2);
        Assert.Equal(25.0, t.TargetTemperature);
    }

    [Fact]
    public async Task Locks_lights_sirens_and_meters()
    {
        await using var rig = await StartAsync();
        var (door, doorNode, doorMock) = Add(rig, 12, Any, CommandClasses.DoorLock, CommandClasses.Battery);
        (await door.As<ILock>()!.LockAsync()).ThrowIfFailure();
        Assert.Equal(0xFF, (int)Last<DoorLockOperationSet>(doorMock)!.Mode);
        doorNode.SetValue(DoorLockCc.CurrentMode(), 0);
        Assert.False(door.As<ILock>()!.IsLocked);
        doorNode.SetValue(BatteryCc.Level(), 80);
        Assert.Equal(80, door.As<IBattery>()!.Level);

        var (light, _, lightMock) = Add(rig, 13, Any, CommandClasses.ColorSwitch);
        (await light.As<IColorLight>()!.SetColorAsync("#ff8800")).ThrowIfFailure();
        Assert.Contains(Last<ColorSwitchSet>(lightMock)!.Colors, c => c.Value == 0x88);
        Assert.True((await light.As<IColorLight>()!.SetColorAsync("orange")).IsFailure);

        var (siren, sirenNode, sirenMock) = Add(rig, 14, Any, CommandClasses.SoundSwitch);
        sirenNode.SetValue(SoundSwitchCc.ToneNameValue(3), "Alarm");
        Assert.Equal("Alarm", siren.As<ISiren>()!.Tones[3]);
        (await siren.As<ISiren>()!.PlayAsync(3)).ThrowIfFailure();
        Assert.Equal(3, Last<SoundSwitchTonePlaySet>(sirenMock)!.ToneId);

        var (plug, plugNode, _) = Add(rig, 15, Any, CommandClasses.Meter);
        plugNode.SetValue(MeterCc.MeterValue(1, MeterRateType.Consumed, 0), 12.5);
        plugNode.SetMetadata(MeterCc.MeterValue(1, MeterRateType.Consumed, 0), new ValueMetadata { Label = "Energy", Unit = "kWh" });
        Assert.Equal((12.5, null), (plug.As<IMeter>()!.Energy, plug.As<IMeter>()!.Power));
        Assert.Equal(ZWaveErrors.NotSupported, (await plug.As<IMeter>()!.ResetAsync()).Error!.Code);
    }

    [Fact]
    public async Task Sensors_detectors_and_buttons()
    {
        await using var rig = await StartAsync();
        var (sensor, node, _) = Add(rig, 16, Any, CommandClasses.MultilevelSensor, CommandClasses.Notification, CommandClasses.CentralScene);
        node.SetValue(MultilevelSensorCc.SensorValue(1), 21.5);
        node.SetMetadata(MultilevelSensorCc.SensorValue(1), new ValueMetadata { Label = "Air temperature", Unit = "°C" });
        Assert.Equal(("Air temperature", 21.5, "°C"), (sensor.As<ISensor>()!.Readings[0].Name, sensor.As<ISensor>()!.Readings[0].Value, sensor.As<ISensor>()!.Readings[0].Unit));

        Assert.Null(sensor.As<IDetector>()); // nothing to detect yet
        var door = new ValueId(CommandClasses.Notification, 0, "Access Control", "Door state");
        node.SetMetadata(door, new ValueMetadata { Label = "Door state", States = new Dictionary<long, string> { [0x16] = "Open", [0x17] = "Closed" } });
        node.SetValue(door, 0x17);
        Assert.Equal((false, "Closed"), (sensor.As<IDetector>()!.Detections[0].IsActive, sensor.As<IDetector>()!.Detections[0].State));
        node.SetValue(door, 0x16);
        Assert.True(sensor.As<IDetector>()!.Detections[0].IsActive);

        node.SetValue(CentralSceneCc.SceneCount(), 2);
        Assert.Equal(["Button 1", "Button 2"], sensor.As<IButtons>()!.Buttons.Select(b => b.Label));
        Assert.Contains("\"buttons\"", new DevicesDescription(default, "x", [DeviceDescription.Of(sensor)]).ToJson());
    }

    private sealed class Special : TestDevice, ISwitch
    {
        public byte Endpoint => 0;
        public bool? IsOn => true;
        public int Calls;
        public Task<Result> TurnOnAsync(CancellationToken cancellationToken = default) { Calls++; return Task.FromResult(Result.Success()); }
        public Task<Result> TurnOffAsync(CancellationToken cancellationToken = default) => TurnOnAsync(cancellationToken);
    }

    [Fact]
    public async Task A_device_class_may_do_it_its_own_way()
    {
        await using var rig = await StartAsync(TestDevice.For(() => new Special()));
        rig.Network.Add(new MockNode(20) { Handler = _ => [] });
        var node = rig.Driver.GetOrAddNode(20);
        node.SetCc(CommandClasses.BinarySwitch, new CcSupport(true, Version: 1));
        node.SetValue(ManufacturerSpecificCc.ManufacturerId, 0x1234);
        node.SetValue(ManufacturerSpecificCc.ProductType, 1);
        node.SetValue(ManufacturerSpecificCc.ProductId, 1);
        var device = Assert.IsType<Special>(rig.Driver.GetDevice(20).ValueOrThrow());
        Assert.Same(device, device.As<ISwitch>());
        Assert.Same(device, Assert.Single(device.Capabilities));
        (await device.Functions["turnOn"].InvokeAsync()).ThrowIfFailure();
        Assert.Equal(1, device.Calls);
    }

    [Fact]
    public void Settings_for_a_purpose_are_found_on_any_device()
    {
        var zen72 = DeviceCatalogTests.Devices.Single(d => d.Info.Id == "zooz/zen72");
        Assert.Equal("Auto Turn-Off Timer", zen72.Settings.For(SettingPurpose.AutoOff)[0].Label);
        Assert.NotEmpty(zen72.Settings.For(SettingPurpose.Orientation)); // orientation.momentary
        Assert.Empty(zen72.Settings.For(SettingPurpose.MotionSensitivity));
    }
}
