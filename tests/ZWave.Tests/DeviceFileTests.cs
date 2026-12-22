using System.Text.Json;
using CL.ZWave.Cc;
using CL.ZWave.Cc.Application;
using CL.ZWave.Cc.Management;
using CL.ZWave.Core;
using CL.ZWave.Devices;
using CL.ZWave.Devices.Features;
using CL.ZWave.Devices.Files;
using CL.ZWave.Devices.Views;
using CL.ZWave.Nodes;
using ZWave.Tests.Mocks;

namespace ZWave.Tests;

/// <summary>The device file formats, the repository, the collection in CL.ZWave/devices, and the views.</summary>
public class DeviceFileTests
{
    /// <summary>The repository's CL.ZWave/devices folder.</summary>
    internal static string CollectionFolder { get; } = FindCollection();

    /// <summary>The collection, loaded once.</summary>
    internal static DeviceRepository Collection { get; } = DeviceRepository.Load(CollectionFolder);

    private static string FindCollection()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "CL.ZWave", "devices");
            if (Directory.Exists(candidate)) return candidate;
        }
        // Built outside the repository (e.g. -o elsewhere): fall back to the source tree of this file.
        return Path.GetFullPath(Path.Combine(SourceDir(), "..", "..", "CL.ZWave", "devices"));
    }

    private static string SourceDir([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [Fact]
    public void Every_file_in_the_collection_loads_without_errors()
    {
        Assert.True(Collection.Errors.Count == 0, string.Join("\n", Collection.Errors));
        var ids = Collection.Devices.Select(d => d.Id).Order().ToList();
        Assert.Equal(["aeotec/zw100-multisensor-6", "danfoss/lc-13", "everspring/ac301", "everspring/an179", "telldus/tzwp-102", "wintop/mini-keypad-rfid"], ids);
        Assert.All(ids, id => Assert.NotNull(Collection.Get(id)!.App));
        Assert.All(Collection.Devices, d => Assert.NotNull(d.Credits));
    }

    [Fact]
    public void Collection_matches_the_owners_devices()
    {
        Assert.Equal("wintop/mini-keypad-rfid", Collection.Find(new DeviceId(0x0097, 0x6131, 0x4501))!.Device.Id);
        Assert.Equal("everspring/ac301", Collection.Find(new DeviceId(0x0060, 0x0015, 0x0001))!.Device.Id);
        Assert.Equal("aeotec/zw100-multisensor-6", Collection.Find(new DeviceId(0x0086, 0x0002, 0x0064))!.Device.Id);
        Assert.Equal("everspring/an179", Collection.Find(new DeviceId(0x0060, 0x0004, 0x0008))!.Device.Id);
        Assert.Equal("telldus/tzwp-102", Collection.Find(new DeviceId(0x0176, 0x0003, 0x0003))!.Device.Id);
        Assert.Equal("danfoss/lc-13", Collection.Find(new DeviceId(0x0002, 0x0005, 0x0004))!.Device.Id);
        Assert.Null(Collection.Find(new DeviceId(0x0097, 0x6943, 0x4501)));

        // Firmware-dependent parameters of the MultiSensor 6 (parameter 41 differs between 1.6, 1.9 and 1.10).
        var zw100 = Collection.Get("aeotec/zw100-multisensor-6")!.Device;
        Assert.Contains(zw100.ParametersFor(new Version(1, 6)), p => p.Number == 41 && p.BitMask == 0xffff);
        Assert.DoesNotContain(zw100.ParametersFor(new Version(1, 10)), p => p.Number == 41 && p.BitMask == 0xffff);
        Assert.Contains(zw100.ParametersFor(new Version(1, 10)), p => p.Number == 41 && p.BitMask == 0xffff0000);
    }

    [Fact]
    public void Find_prefers_earlier_folders_then_the_most_specific_match_and_checks_firmware()
    {
        var repo = new DeviceRepository();
        Assert.True(repo.Add(Device("app/any", """[ { "manufacturerId": "0x0001" } ]""")));
        Assert.True(repo.Add(Device("app/fw2", """[ { "manufacturerId": "0x0002", "productType": "0x0001", "productId": "0x0001", "firmware": { "min": "2.0" } } ]""")));
        Assert.True(repo.Add(Device("shared/exact", """[ { "manufacturerId": "0x0001", "productType": "0x0001", "productId": "0x0001" } ]""")));
        Assert.True(repo.Add(Device("shared/old", """[ { "manufacturerId": "0x0002" } ]""")));
        Assert.False(repo.Add(Device("app/any", """[ { "manufacturerId": "0x0009" } ]"""))); // same ID: the first stays

        Assert.Equal("app/any", repo.Find(new DeviceId(1, 1, 1))!.Device.Id); // earlier wins over more specific
        Assert.Equal("app/fw2", repo.Find(new DeviceId(2, 1, 1), new Version(2, 1))!.Device.Id);
        Assert.Equal("shared/old", repo.Find(new DeviceId(2, 1, 1), new Version(1, 9))!.Device.Id);
        Assert.Equal("app/fw2", repo.Find(new DeviceId(2, 1, 1))!.Device.Id); // unknown firmware matches any range
        Assert.Null(repo.Find(new DeviceId(9, 1, 1)));
        Assert.Empty(repo.Errors);
    }

    private static string Device(string id, string match) =>
        $$"""{ "id": "{{id}}", "manufacturer": "M", "name": "N", "match": {{match}} }""";

    [Theory]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N" }""", "$.match", "Required")]
    [InlineData("""{ "id": "X Y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": "0x1" } ] }""", "$.id", "manufacturer-folder")]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": "0x10000" } ] }""", "$.match[0].manufacturerId", "0xFFFF")]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": 1 } ], "parameters": [ { "number": 1, "label": "P", "size": 8 } ] }""", "$.parameters[0].size", "1 to 4")]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": 1 } ], "parameters": [ { "number": 1, "label": "P", "max": 300 } ] }""", "$.parameters[0].max", "does not fit")]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": 1 } ], "parameters": [ { "number": 1, "label": "P" }, { "number": 1, "label": "Q" } ] }""", "$.parameters[1]", "already defined")]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": 1 } ], "features": [ { "type": "teleport", "id": "t" } ] }""", "$.features[0].type", "credentialSlots")]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": 1 } ], "features": [ { "type": "credentialSlots", "id": "s", "slots": { "from": 5, "to": 2 } } ] }""", "$.features[0].slots", "from <= to")]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": 1 } ], "interview": { "userCodes": "wipe" } }""", "$.interview.userCodes", "leave")]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": 1 } ], "values": [ { "value": { "cc": "Nope", "property": "p" }, "preset": 1 } ] }""", "$.values[0].value.cc", "command class")]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": 1 } ], "colour": "red" }""", "$.colour", "Unknown field")]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": 1 } ], "poll": [ { "value": { "cc": "BinarySwitch", "property": "currentValue" }, "seconds": 10 } ] }""", "$.poll[0].seconds", "60 to 86400")]
    [InlineData("""{ "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": 1 } ], "poll": [ { "seconds": 120 } ] }""", "$.poll[0].value", "Required")]
    [InlineData("""{ "id": "x/y", """, "line", "Not valid JSON")]
    public void Invalid_device_files_are_reported_with_the_field(string json, string path, string message)
    {
        var errors = new List<DeviceFileError>();
        Assert.Null(DeviceFileReader.ReadDevice(json, "test.json", errors));
        Assert.Contains(errors, e => e.Path.StartsWith(path, StringComparison.Ordinal) && e.Message.Contains(message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{ "device": "x/y", "views": [ { "id": "v", "title": "V", "widgets": [ { "type": "dial" } ] } ] }""", "$.views[0].widgets[0].type", "Unknown widget type")]
    [InlineData("""{ "device": "x/y", "views": [ { "id": "v", "title": "V", "widgets": [ { "type": "parameter" } ] } ] }""", "$.views[0].widgets[0].parameter", "parameter number")]
    [InlineData("""{ "device": "x/y", "views": [ { "id": "v", "title": "V", "widgets": [ { "type": "sensor" } ] } ] }""", "$.views[0].widgets[0].value", "needs a value")]
    [InlineData("""{ "device": "x/y", "views": [] }""", "$.views", "At least one view")]
    public void Invalid_app_files_are_reported_with_the_field(string json, string path, string message)
    {
        var errors = new List<DeviceFileError>();
        Assert.Null(DeviceFileReader.ReadApp(json, "test.app.json", errors));
        Assert.Contains(errors, e => e.Path.StartsWith(path, StringComparison.Ordinal) && e.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void Folder_files_must_sit_where_their_ID_says_and_apps_need_their_device()
    {
        var root = Path.Combine(Path.GetTempPath(), $"zwave-devices-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "acme"));
            Directory.CreateDirectory(Path.Combine(root, "schema"));
            File.WriteAllText(Path.Combine(root, "manufacturers.json"), "{}");
            File.WriteAllText(Path.Combine(root, "schema", "device.schema.json"), "{ \"not\": \"a device\" }");
            File.WriteAllText(Path.Combine(root, "acme", "plug.json"), Device("acme/plug", """[ { "manufacturerId": 1 } ]"""));
            File.WriteAllText(Path.Combine(root, "acme", "moved.json"), Device("acme/other", """[ { "manufacturerId": 2 } ]"""));
            File.WriteAllText(Path.Combine(root, "acme", "lonely.app.json"), """{ "device": "acme/lonely", "views": [ { "id": "v", "title": "V", "widgets": [ { "type": "battery" } ] } ] }""");

            var repo = DeviceRepository.Load(root);
            Assert.Equal(["acme/plug"], repo.Devices.Select(d => d.Id));
            Assert.Contains(repo.Errors, e => e.Source.EndsWith("moved.json", StringComparison.Ordinal) && e.Path == "$.id");
            Assert.Contains(repo.Errors, e => e.Source.EndsWith("lonely.app.json", StringComparison.Ordinal) && e.Message.Contains("no device file", StringComparison.Ordinal));
            Assert.Equal(2, repo.Errors.Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Feature_types_can_be_registered_by_applications()
    {
        FeatureRegistry.Register(new NoopFeatureType());
        var errors = new List<DeviceFileError>();
        var file = DeviceFileReader.ReadDevice("""
            { "id": "x/y", "manufacturer": "M", "name": "N", "match": [ { "manufacturerId": 1 } ],
              "features": [ { "type": "test-noop", "id": "n" } ] }
            """, "test.json", errors);
        Assert.Empty(errors);
        var handler = new DeviceFileHandler(new DeviceEntry(file!, null));
        Assert.IsType<NoopFeature>(handler.Features["n"]);
    }

    private sealed class NoopFeatureType : IDeviceFeatureType
    {
        public string Name => "test-noop";
        public IEnumerable<FeatureMessage> Validate(JsonElement settings) => [];
        public DeviceFeature Create(DeviceFeatureConfig config) => new NoopFeature(config);
    }

    private sealed class NoopFeature(DeviceFeatureConfig config) : DeviceFeature(config);

    // ── Views ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Plug_view_comes_from_its_app_file_and_skips_values_the_node_lacks()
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
        node.SetValue(new ValueId(CommandClasses.Meter, 0, "value", "66049"), 12.5);
        node.SetValue(new ValueId(CommandClasses.Meter, 0, "value", "65537"), 0.8);

        var view = ViewBuilder.Build(node);
        Assert.False(view.IsGeneric);
        Assert.Equal("telldus/tzwp-102", view.DeviceId);
        Assert.Equal("plug", view.Icon);
        var main = view.Views[0].Widgets;
        var power = Assert.Single(main, w => w.Type == WidgetType.Switch);
        Assert.Equal(true, power.Value!.Current);
        Assert.Equal(BinarySwitchCc.TargetValue(), power.Target);
        Assert.Equal(2, main.Count(w => w.Type == WidgetType.Meter)); // no current (A) value: left out
        Assert.Contains(main, w => w is { Type: WidgetType.Meter, Unit: "W" } && Equals(w.Value!.Current, 12.5));
        Assert.Contains(main, w => w is { Type: WidgetType.Button, Label: "Reset energy counter" } && Equals(w.Press, true));
        // Settings: every parameter of the file, with its metadata.
        var settings = view.Views.Single(v => v.Id == "settings").Widgets;
        Assert.Equal(node.DeviceFile!.Parameters.Count, settings.Count);
        Assert.All(settings, w => Assert.Equal(WidgetType.Parameter, w.Type));
    }

    [Fact]
    public async Task Keypad_view_shows_the_slots_feature()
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

        var view = ViewBuilder.Build(rig.Driver.Nodes[12]);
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
    public async Task Nodes_without_files_get_a_generic_view_and_actions_reach_the_device()
    {
        await using var rig = await DeviceHandlerTests.StartAsync(repository: DeviceRepository.Empty);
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
        node.SetValue(ConfigurationCc.ParamValue(7), 3L);

        var view = ViewBuilder.Build(node);
        Assert.True(view.IsGeneric);
        Assert.Equal("Node 4", view.Name);
        var main = view.Views.Single(v => v.Id == "main").Widgets;
        var sw = Assert.Single(main, w => w.Type == WidgetType.Switch);
        Assert.Contains(main, w => w.Type == WidgetType.Sensor && Equals(w.Value!.Current, 21.5));
        var parameter = Assert.Single(view.Views.Single(v => v.Id == "settings").Widgets);
        Assert.Equal(7, parameter.Parameter);

        var set = await WidgetActions.InvokeAsync(rig.Driver, 4, new WidgetAction(WidgetActionKind.Set, sw.Target, JsonDocument.Parse("true").RootElement));
        Assert.True(set.IsSuccess, set.Error?.Message);
        lock (mock.Received) Assert.Contains(mock.Received, c => c is BinarySwitchSet { TargetValue: true });

        var missing = await WidgetActions.InvokeAsync(rig.Driver, 4, new WidgetAction(WidgetActionKind.Feature, Feature: "slots", Action: "learn"));
        Assert.True(missing.IsFailure);
        Assert.True((await WidgetActions.InvokeAsync(rig.Driver, 99, new WidgetAction(WidgetActionKind.Refresh, sw.Value!.Id))).IsFailure);
    }

    [Fact]
    public async Task Thermostat_nodes_get_a_generic_thermostat()
    {
        await using var rig = await DeviceHandlerTests.StartAsync(repository: DeviceRepository.Empty);
        rig.Network.Add(new MockNode(3) { Nif = [CommandClasses.ThermostatSetpoint, CommandClasses.MultilevelSensor] });
        (await rig.Driver.InterviewNodeAsync(3)).ThrowIfFailure();
        var node = rig.Driver.Nodes[3];
        node.SetValue(CL.ZWave.Cc.Specialized.ThermostatSetpointCc.Setpoint(1), 22.0);
        node.SetValue(MultilevelSensorCc.SensorValue(1), 20.5);

        var view = ViewBuilder.Build(node);
        Assert.Equal("thermostat", view.Icon);
        var thermostat = Assert.Single(view.Views[0].Widgets, w => w.Type == WidgetType.Thermostat);
        Assert.Equal(22.0, thermostat.Bindings["setpoint"].Current);
        Assert.Equal(20.5, thermostat.Bindings["temperature"].Current);
        Assert.Equal(CL.ZWave.Cc.Specialized.ThermostatSetpointCc.Setpoint(1), thermostat.Target);
    }
}
