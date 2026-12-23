using System.Text.Json;
using CL.Domotics.Protocols.ZWave;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Cc.Management;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices;
using CL.Domotics.Devices.Aeotec;
using CL.Domotics.Devices.Everspring;
using CL.Domotics.Devices.Telldus;
using CL.Domotics.Protocols.ZWave.Devices.Views;
using CL.Domotics.Protocols.ZWave.Nodes;
using Domotics.Tests.Mocks;
using static Domotics.Tests.DeviceHandlerTests;

namespace Domotics.Tests;

/// <summary>The devices of CL.Domotics.Protocols.ZWave.Devices, and what every device has: settings, functions and views.</summary>
public class DeviceTests
{
    /// <summary>The devices written by hand; <see cref="DeviceCatalogTests"/> checks the others.</summary>
    public static TheoryData<string> Ids =>
        ["aeotec/zw100-multisensor-6", "danfoss/lc-13", "everspring/ac301", "everspring/an179", "telldus/tzwp-102", "wintop/mini-keypad-rfid"];

    // ── The collection ─────────────────────────────────────────────────────

    /// <summary>What a reader of device files would check: here for the devices written by hand.</summary>
    [Theory]
    [MemberData(nameof(Ids))]
    public void Every_device_is_complete_and_its_settings_make_sense(string id)
    {
        var device = DeviceCatalogTests.Devices.Single(d => d.Info.Id == id);
        Assert.False(string.IsNullOrWhiteSpace(device.Info.Manufacturer));
        Assert.NotEmpty(device.Views);
        foreach (var s in device.Settings.Defined)
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Description), s.Name);
            if (s.Recommended is not { } r || s.Parameter is null) continue;
            Assert.False(s.IsReadOnly, s.Name);
            var (min, max) = s.Range;
            var value = Convert.ToInt64(r.Value);
            Assert.True(s.Options.ContainsKey(value) || (!s.OnlyOptions && value >= min && value <= max), $"{s}: {value} cannot be set");
        }
    }

    [Fact]
    public void Settings_depend_on_the_firmware()
    {
        var all = new MultiSensor6Settings().Defined.Where(s => s.Name == "TemperatureChangeThreshold").ToList();
        Assert.Equal(0xFFFF, Assert.Single(all, s => s.AppliesTo(new Version(1, 6))).BitMask);
        Assert.Equal(0xFFFF0000, Assert.Single(all, s => s.AppliesTo(new Version(1, 10))).BitMask);
        Assert.DoesNotContain(all, s => s.AppliesTo(null));
    }

    // ── Settings and functions ─────────────────────────────────────────────

    private static MockNode Plug(ushort id, Dictionary<int, long> parameters) => new(id)
    {
        Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.Configuration, CommandClasses.BinarySwitch],
        Handler = cc =>
        {
            if (cc is ConfigurationSet s) parameters[s.Parameter] = s.Value ?? 0;
            return cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x0176, 0x0003, 0x0003)],
                BinarySwitchGet => [new BinarySwitchReport(true)],
                ConfigurationGet g => [new ConfigurationReport(g.Parameter, parameters.GetValueOrDefault(g.Parameter), g.Parameter > 100 ? 4 : g.Parameter == 16 ? 2 : 1)],
                _ => [],
            };
        },
    };

    [Fact]
    public async Task Settings_are_set_by_property_or_name_with_numbers_names_and_checks()
    {
        var parameters = new Dictionary<int, long> { [2] = 0, [16] = 50, [101] = 600 };
        await using var rig = await StartAsync();
        var mock = rig.Network.Add(Plug(11, parameters));
        mock.Context.GetSupportedVersion = (_, _, _) => 1;
        (await rig.Driver.InterviewNodeAsync(11)).ThrowIfFailure();
        var plug = Assert.IsType<TZWP102>(rig.Driver.GetDevice(11).ValueOrThrow());

        Assert.Same(plug.Settings.PowerReportInterval, plug.Settings["powerReportInterval"]);
        Assert.Equal(600L, Convert.ToInt64(plug.Settings.PowerReportInterval.Value));
        (await plug.Settings["powerReportInterval"].SetAsync(300)).ThrowIfFailure();
        (await plug.Settings.StateAfterPowerFailure.SetAsync("always on")).ThrowIfFailure();
        (await plug.Settings.OvercurrentProtection.SetAsync(true)).ThrowIfFailure();
        Assert.Equal((300, 1, 1), (parameters[101], parameters[2], parameters[1]));
        Assert.True(plug.Settings.PowerReportInterval.IsAsRecommended);
        (await plug.Settings.PowerReportInterval.ResetAsync()).ThrowIfFailure();
        Assert.Equal(600, parameters[101]);

        Assert.Contains("0 and 2500", (await plug.Settings.PowerChangeThreshold.SetAsync(5000)).Error!.Message);
        Assert.Contains("Always off", (await plug.Settings.StateAfterPowerFailure.SetAsync(7)).Error!.Message);
        Assert.True((await plug.Settings.StateAfterPowerFailure.SetAsync("sometimes")).IsFailure);
        Assert.True((await plug.Settings.PowerChangeThreshold.SetAsync(1.5)).IsFailure);
        Assert.Equal(50, parameters[16]);
        Assert.Throws<KeyNotFoundException>(() => plug.Settings["nothing"]);
        Assert.Null(plug.Settings.Find("nothing"));

        parameters[16] = 75;
        Assert.Equal(75L, Convert.ToInt64((await plug.Settings.PowerChangeThreshold.ReadAsync()).ValueOrThrow()));
    }

    [Theory]
    [InlineData(1, true)]  // one answer lost: asked again
    [InlineData(99, false)] // no answer at all: not asked twice
    public async Task A_setting_whose_answer_got_lost_is_read_again(int losing, bool known)
    {
        await using var rig = await StartAsync();
        var asked = new Dictionary<int, int>();
        var mock = Plug(11, new() { [1] = 1 });
        var answer = mock.Handler;
        mock.Handler = cc =>
        {
            if (cc is not ConfigurationGet g) return answer(cc);
            asked[g.Parameter] = asked.GetValueOrDefault(g.Parameter) + 1;
            return losing == 99 || (g.Parameter == losing && asked[g.Parameter] == 1) ? [] : answer(cc);
        };
        mock.Context.GetSupportedVersion = (_, _, _) => 1;
        rig.Network.Add(mock);
        (await rig.Driver.InterviewNodeAsync(11)).ThrowIfFailure();
        var plug = Assert.IsType<TZWP102>(rig.Driver.GetDevice(11).ValueOrThrow());
        Assert.Equal(known, plug.Settings.OvercurrentProtection.Value is not null);
        Assert.Equal(known ? 2 : 1, asked[1]);
        Assert.Equal(1, asked[16]);
    }

    [Fact]
    public async Task Functions_can_be_listed_and_run_and_have_a_method()
    {
        await using var rig = await StartAsync();
        var mock = rig.Network.Add(Plug(11, []));
        (await rig.Driver.InterviewNodeAsync(11)).ThrowIfFailure();
        var plug = Assert.IsType<TZWP102>(rig.Driver.GetDevice(11).ValueOrThrow());
        Assert.True(plug.IsOn);
        Assert.Equal(["turnOn", "turnOff", "resetEnergy"], plug.Functions.Select(f => f.Name));

        Assert.Equal("It is off.", (await plug.Functions["TurnOff"].InvokeAsync()).ValueOrThrow().Message);
        lock (mock.Received) Assert.Contains(mock.Received, c => c is BinarySwitchSet { TargetValue: false });
        (await plug.TurnOnAsync()).ThrowIfFailure();
        lock (mock.Received) Assert.Contains(mock.Received, c => c is BinarySwitchSet { TargetValue: true });
        (await plug.ResetEnergyAsync()).ThrowIfFailure();
        lock (mock.Received) Assert.Contains(mock.Received, c => c is MeterReset);
    }

    [Fact]
    public async Task Functions_check_their_arguments()
    {
        var set = new AC301().Functions["setTemperature"];
        Assert.Contains("needs temperature", (await set.InvokeAsync()).Error!.Message);
        Assert.Contains("between 5 and 35", (await set.InvokeAsync(new() { ["temperature"] = 40 })).Error!.Message);
        Assert.Contains("must be a number", (await set.InvokeAsync(new() { ["temperature"] = "warm" })).Error!.Message);
    }

    [Fact]
    public void A_name_can_only_be_used_once()
    {
        Assert.Throws<ArgumentException>(() => new TestSettings(new DeviceSetting(1, "A") { Label = "a" }, new DeviceSetting(2, "a") { Label = "b" }));
        _ = new TestSettings(new DeviceSetting(1, "A") { Label = "a", FirmwareMax = new(1, 9) }, new DeviceSetting(1, "A") { Label = "b", FirmwareMin = new(2, 0) });
    }

    private sealed class MyPlug : TZWP102
    {
        public override DeviceInfo Info => base.Info with { Name = "Christmas tree" };
    }

    [Fact]
    public async Task An_application_can_derive_from_a_device_and_wins_over_the_collection()
    {
        await using var rig = await StartAsync([new("Mine", [new DeviceMatch(0x0176, 0x0003, 0x0003)], () => new MyPlug())]);
        rig.Network.Add(Plug(11, []));
        (await rig.Driver.InterviewNodeAsync(11)).ThrowIfFailure();
        var plug = Assert.IsType<MyPlug>(rig.Driver.GetDevice(11).ValueOrThrow());
        Assert.Equal("Telldus Christmas tree", plug.DisplayName);
        Assert.True(plug.IsOn);
    }

    [Fact]
    public async Task Unknown_devices_are_generic_until_they_are_known()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(Plug(11, []));
        var node = rig.Driver.GetOrAddNode(11);
        var unknown = Assert.IsType<GenericDevice>(rig.Driver.GetDevice(11).ValueOrThrow());
        Assert.Same(unknown, rig.Driver.GetDevice(11).ValueOrThrow());
        Assert.Equal("Node 11", unknown.Info.FullName);
        node.SetMetadata(ConfigurationCc.ParamValue(9), ValueMetadata.Number("Delay", 0, 10));
        Assert.Equal("Delay", unknown.Settings["parameter9"].Label);

        (await rig.Driver.InterviewNodeAsync(11)).ThrowIfFailure();
        Assert.IsType<TZWP102>(rig.Driver.GetDevice(11).ValueOrThrow());
    }

    // ── Views ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Plug_view_comes_from_its_device_and_skips_values_the_node_lacks()
    {
        await using var rig = await DeviceHandlerTests.StartAsync();
        rig.Network.Add(new MockNode(11)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.BinarySwitch, CommandClasses.Meter],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x0176, 0x0003, 0x0003)],
                BinarySwitchGet => [new BinarySwitchReport(true)],
                _ => [],
            },
        });
        (await rig.Driver.InterviewNodeAsync(11)).ThrowIfFailure();
        var node = rig.Driver.Nodes[11];
        var device = rig.Driver.GetDevice(11).ValueOrThrow();
        node.SetValue(new ValueId(CommandClasses.Meter, 0, "value", "66049"), 12.5);
        node.SetValue(new ValueId(CommandClasses.Meter, 0, "value", "65537"), 0.8);

        var view = ViewBuilder.Build(device);
        Assert.False(view.IsGeneric);
        Assert.Equal("telldus/tzwp-102", view.DeviceId);
        Assert.Equal("plug", view.Icon);
        var main = view.Views[0].Widgets;
        var power = Assert.Single(main, w => w.Type == WidgetType.Switch);
        Assert.Equal(true, power.Value!.Current);
        Assert.Equal(BinarySwitchCc.TargetValue(), power.Target);
        Assert.Equal(2, main.Count(w => w.Type == WidgetType.Meter)); // no current (A) value: left out
        Assert.Contains(main, w => w is { Type: WidgetType.Meter, Unit: "W" } && Equals(w.Value!.Current, 12.5));
        Assert.Contains(main, w => w is { Type: WidgetType.Button, Label: "Reset energy counter" } && w.Actions.SequenceEqual(["resetEnergy"]));
        // Settings: every parameter of the device, with its metadata.
        var settings = view.Views.Single(v => v.Id == "settings").Widgets;
        Assert.Equal(device.Settings.Count(), settings.Count);
        Assert.All(settings, w => Assert.Equal(WidgetType.Parameter, w.Type));
    }

    [Fact]
    public async Task Keypad_view_shows_the_slots()
    {
        await using var rig = await DeviceHandlerTests.StartAsync();
        var mock = rig.Network.Add(new MockNode(12)
        {
            Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true },
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.Battery, CommandClasses.WakeUp],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x0097, 0x6131, 0x4501)],
                BatteryGet => [new BatteryReport(100)],
                _ => [],
            },
        });
        await DeviceHandlerTests.InterviewSleepingAsync(rig, mock);

        var view = ViewBuilder.Build(rig.Driver.GetDevice(12).ValueOrThrow());
        Assert.Equal("security", view.Category);
        var widgets = view.Views[0].Widgets;
        Assert.Contains(widgets, w => w is { Type: WidgetType.Battery, Unit: "%" } && Equals(w.Value!.Current, (byte)100) || w.Type == WidgetType.Battery);
        var slots = Assert.Single(widgets, w => w.Type == WidgetType.CredentialSlots);
        Assert.Equal("slots", slots.Feature);
        Assert.Equal(["learn", "store", "clear", "read", "refresh"], slots.Actions);
        Assert.NotNull(slots.State);
        Assert.DoesNotContain(widgets, w => w.Type == WidgetType.BinarySensor); // no Notification CC on this mock

        // The demo app serializes views like this; the page reads these names.
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        };
        var json = JsonSerializer.Serialize(view, options);
        Assert.Contains("\"type\":\"credentialSlots\"", json, StringComparison.Ordinal);
        Assert.Contains("\"slots\":[{\"slot\":1,\"occupied\":false", json, StringComparison.Ordinal);
        Assert.Contains("\"commandClass\":\"battery\"", json, StringComparison.Ordinal);
        var action = JsonSerializer.Deserialize<WidgetAction>("""{"kind":"set","value":{"commandClass":"binarySwitch","endpoint":0,"property":"targetValue"},"argument":true}""", options)!;
        Assert.Equal(WidgetActionKind.Set, action.Kind);
        Assert.Equal(BinarySwitchCc.TargetValue(), action.Value);
    }

    [Fact]
    public async Task Unknown_devices_get_a_generic_view_and_actions_reach_the_device()
    {
        await using var rig = await DeviceHandlerTests.StartAsync(catalog: []);
        var mock = rig.Network.Add(new MockNode(4)
        {
            Nif = [CommandClasses.BinarySwitch, CommandClasses.MultilevelSensor, CommandClasses.Configuration, CommandClasses.Version],
            Handler = cc => cc switch
            {
                VersionCommandClassGet v => [new VersionCommandClassReport(v.RequestedCc, 1)],
                BinarySwitchGet => [new BinarySwitchReport(false)],
                MultilevelSensorGet => [new MultilevelSensorReport(1, 0, 21.5)],
                _ => [],
            },
        });
        (await rig.Driver.InterviewNodeAsync(4)).ThrowIfFailure();
        var node = rig.Driver.Nodes[4];
        var device = rig.Driver.GetDevice(4).ValueOrThrow();
        node.SetValue(ConfigurationCc.ParamValue(7), 3L);

        var view = ViewBuilder.Build(device);
        Assert.True(view.IsGeneric);
        Assert.Equal("Node 4", view.Name);
        var main = view.Views.Single(v => v.Id == "main").Widgets;
        var sw = Assert.Single(main, w => w.Type == WidgetType.Switch);
        Assert.Contains(main, w => w.Type == WidgetType.Sensor && Equals(w.Value!.Current, 21.5));
        var parameter = Assert.Single(view.Views.Single(v => v.Id == "settings").Widgets);
        Assert.Equal(7, parameter.Parameter);

        var set = await WidgetActions.InvokeAsync(device, new WidgetAction(WidgetActionKind.Set, sw.Target, JsonDocument.Parse("true").RootElement));
        Assert.True(set.IsSuccess, set.Error?.Message);
        lock (mock.Received) Assert.Contains(mock.Received, c => c is BinarySwitchSet { TargetValue: true });

        var missing = await WidgetActions.InvokeAsync(device, new WidgetAction(WidgetActionKind.Function, Function: "learn"));
        Assert.True(missing.IsFailure);
        Assert.True(rig.Driver.GetDevice(99).IsFailure);
    }

    [Fact]
    public async Task Thermostat_nodes_get_a_generic_thermostat()
    {
        await using var rig = await DeviceHandlerTests.StartAsync(catalog: []);
        rig.Network.Add(new MockNode(3) { Nif = [CommandClasses.ThermostatSetpoint, CommandClasses.MultilevelSensor] });
        (await rig.Driver.InterviewNodeAsync(3)).ThrowIfFailure();
        var node = rig.Driver.Nodes[3];
        var device = rig.Driver.GetDevice(3).ValueOrThrow();
        node.SetValue(CL.Domotics.Protocols.ZWave.Cc.Specialized.ThermostatSetpointCc.Setpoint(1), 22.0);
        node.SetValue(MultilevelSensorCc.SensorValue(1), 20.5);

        var view = ViewBuilder.Build(device);
        Assert.Equal("thermostat", view.Icon);
        var thermostat = Assert.Single(view.Views[0].Widgets, w => w.Type == WidgetType.Thermostat);
        Assert.Equal(22.0, thermostat.Bindings["setpoint"].Current);
        Assert.Equal(20.5, thermostat.Bindings["temperature"].Current);
        Assert.Equal(CL.Domotics.Protocols.ZWave.Cc.Specialized.ThermostatSetpointCc.Setpoint(1), thermostat.Target);
    }
}
