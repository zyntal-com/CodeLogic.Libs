using CL.Zwave.Cc;
using CL.Zwave.Cc.Application;
using CL.Zwave.Cc.Management;
using CL.Zwave.Core;
using CL.Zwave.Devices;
using CL.Zwave.Devices.Files;
using CL.Zwave.Devices.Views;
using Zwave.Tests.Mocks;
using static Zwave.Tests.DeviceHandlerTests;

namespace Zwave.Tests;

/// <summary>
/// Recommended settings in device files ("optimized settings"): the files in CL.Zwave/devices, validation, the
/// widget every such device gets, and applying only what is not in place yet.
/// </summary>
public class RecommendationTests
{
    [Theory]
    [InlineData("aeotec/zw100-multisensor-6", 8)]
    [InlineData("telldus/tzwp-102", 4)]
    [InlineData("everspring/ac301", 1)]
    [InlineData("danfoss/lc-13", 1)]
    [InlineData("everspring/an179", 2)]
    [InlineData("wintop/mini-keypad-rfid", 2)]
    public void The_device_files_recommend_settings_with_a_reason(string id, int count)
    {
        var file = DeviceFileTests.Collection.Get(id)!.Device;
        var recs = file.Parameters.Select(p => p.Recommended).Concat(file.Values.Select(v => v.Recommended)).OfType<Recommendation>().ToList();
        Assert.Equal(count, recs.Count);
        Assert.All(recs, r => Assert.False(string.IsNullOrWhiteSpace(r.Reason)));
    }

    [Fact]
    public void Every_parameter_in_the_collection_has_a_description()
    {
        var missing = DeviceFileTests.Collection.Devices.SelectMany(d => d.Parameters.Where(p => string.IsNullOrWhiteSpace(p.Description))
            .Select(p => $"{d.Id} #{p.Number}{(p.BitMask is { } m ? $"[0x{m:x}]" : "")}")).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Parameters_with_options_and_manual_entry_tell_the_page_both()
    {
        var plug = DeviceFileTests.Collection.Devices.Single(d => d.Id == "telldus/tzwp-102");
        var voltage = DeviceFileHandler.MetadataOf(plug.Parameters.Single(p => p.Number == 103));
        Assert.True(voltage.AllowManualEntry);
        Assert.Equal("Disabled", voltage.States![0]);
        Assert.Equal((0d, 2678400d), (voltage.Min, voltage.Max));
        var only = DeviceFileHandler.MetadataOf(new DeviceParameter { Number = 1, Label = "X", AllowManualEntry = false, Options = [new ParameterOption(0, "a")] });
        Assert.False(only.AllowManualEntry);
    }

    [Theory]
    [InlineData("""{ "number": 1, "label": "X", "min": 1, "max": 10, "recommended": { "value": 20, "reason": "r" } }""", "$.parameters[0].recommended.value")]
    [InlineData("""{ "number": 1, "label": "X", "allowManualEntry": false, "options": [ { "value": 0, "label": "a" } ], "recommended": { "value": 1, "reason": "r" } }""", "$.parameters[0].recommended.value")]
    [InlineData("""{ "number": 1, "label": "X", "bitMask": "0x0f", "recommended": { "value": 16, "reason": "r" } }""", "$.parameters[0].recommended.value")]
    [InlineData("""{ "number": 1, "label": "X", "readOnly": true, "recommended": { "value": 1, "reason": "r" } }""", "$.parameters[0].recommended")]
    [InlineData("""{ "number": 1, "label": "X", "recommended": { "value": 1 } }""", "$.parameters[0].recommended.reason")]
    [InlineData("""{ "number": 1, "label": "X", "recommended": { "value": "on", "reason": "r" } }""", "$.parameters[0].recommended.value")]
    public void Bad_recommendations_are_reported_with_their_path(string parameter, string path)
    {
        var errors = new List<DeviceFileError>();
        var file = DeviceFileReader.ReadDevice($$"""
            { "id": "test/x", "manufacturer": "T", "name": "X", "match": [ { "manufacturerId": 1 } ], "parameters": [ {{parameter}} ] }
            """, "x.json", errors);
        Assert.Null(file);
        Assert.Contains(errors, e => e.Path == path);
    }

    /// <summary>A Telldus TZWP-102 (Configuration V1) with factory settings; writes are kept.</summary>
    private static MockNode Plug(ushort id, Dictionary<int, long> parameters) => new(id)
    {
        Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.Configuration],
        Handler = cc => cc switch
        {
            ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x0176, 0x0003, 0x0003)],
            ConfigurationGet g => [new ConfigurationReport(g.Parameter, parameters.GetValueOrDefault(g.Parameter), g.Parameter > 100 ? 4 : g.Parameter == 16 ? 2 : 1)],
            ConfigurationSet s => Store(parameters, s),
            _ => [],
        },
    };

    private static IEnumerable<CommandClass> Store(Dictionary<int, long> parameters, ConfigurationSet s)
    {
        parameters[s.Parameter] = s.Value ?? 0;
        return [];
    }

    [Fact]
    public async Task The_plug_gets_optimized_settings_and_loading_them_writes_only_what_differs()
    {
        var parameters = new Dictionary<int, long> { [1] = 1, [2] = 0, [3] = 1, [4] = 0, [16] = 50, [17] = 10, [101] = 600, [102] = 3600, [103] = 0, [104] = 0 };
        await using var rig = await StartAsync();
        var mock = rig.Network.Add(Plug(11, parameters));
        mock.Context.GetSupportedVersion = (_, _, _) => 1;
        (await rig.Driver.InterviewNodeAsync(11)).ThrowIfFailure();
        var node = rig.Driver.Nodes[11];

        // Every device page with recommendations starts with the "Optimized settings" widget.
        var widget = ViewBuilder.Build(node).Views[0].Widgets[0];
        Assert.Equal(WidgetType.Recommendations, widget.Type);
        Assert.Equal("Optimized settings", widget.Label);
        Assert.Equal(["apply"], widget.Actions);
        var settings = Assert.IsAssignableFrom<IReadOnlyList<RecommendedSetting>>(widget.State);
        Assert.Equal([3], settings.Where(s => s.Applied).Select(s => s.Parameter!.Value));

        // The parameter widgets carry the recommendation too.
        var p16 = ViewBuilder.Build(node).Views.SelectMany(v => v.Widgets).Single(w => w.Type == WidgetType.Parameter && w.Parameter == 16);
        Assert.Equal(new WidgetRecommendation(10, "The power follows the load within 10 W.", false), p16.Recommended);

        var r = await WidgetActions.InvokeAsync(rig.Driver, 11, new WidgetAction(WidgetActionKind.Recommended));
        Assert.True(r.IsSuccess, r.Error?.Message);
        Assert.Equal(3, Assert.IsAssignableFrom<IReadOnlyList<RecommendedResult>>(r.Value).Count);
        lock (mock.Received)
        {
            var sets = mock.Received.OfType<ConfigurationSet>().ToList();
            Assert.Equal([16, 101, 102], sets.Select(s => s.Parameter).Order());
            Assert.Equal(10, sets.Single(s => s.Parameter == 16).Value);
            Assert.Equal(300, sets.Single(s => s.Parameter == 101).Value);
            Assert.Equal(4, sets.Single(s => s.Parameter == 101).ValueSize); // the parameter's size, not the smallest
            Assert.Equal(2, sets.Single(s => s.Parameter == 16).ValueSize);
        }
        var after = ViewBuilder.Build(node).Views[0].Widgets[0];
        Assert.Empty(after.Actions);
        Assert.All(Assert.IsAssignableFrom<IReadOnlyList<RecommendedSetting>>(after.State), s => Assert.True(s.Applied));
    }

    [Fact]
    public async Task The_MultiSensor_bit_fields_are_read_first_and_written_into_the_whole_parameter()
    {
        long p101 = 0x00; // all timed reports off
        var sets = new List<ConfigurationSet>();
        await using var rig = await StartAsync();
        var mock = rig.Network.Add(new MockNode(5)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.Configuration],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x0086, 0x0102, 0x0064)],
                ConfigurationGet { Parameter: 101 } => [new ConfigurationReport(101, p101, 4)],
                ConfigurationGet g => [new ConfigurationReport(g.Parameter, 0, 1)],
                ConfigurationSet s => Keep(s),
                _ => [],
            },
        });

        IEnumerable<CommandClass> Keep(ConfigurationSet s)
        {
            lock (sets) sets.Add(s);
            if (s.Parameter == 101) p101 = s.Value!.Value;
            return [];
        }

        mock.Context.GetSupportedVersion = (_, _, _) => 1;
        (await rig.Driver.InterviewNodeAsync(5)).ThrowIfFailure();
        var node = rig.Driver.Nodes[5];
        var handler = (DeviceFileHandler)node.Device!;
        // As on a network interviewed before device files existed: the bit fields were never read.
        foreach (var mask in new long[] { 0x01, 0x10, 0x20, 0x40, 0x80 }) node.SetValue(ConfigurationCc.ParamValue(101, mask), null);
        lock (mock.Received) mock.Received.Clear();

        var results = await handler.ApplyRecommendedAsync();
        Assert.All(results, r => Assert.True(r.Success, r.Error));
        Assert.Equal(0xF1, p101); // battery, UV, temperature, humidity and light
        lock (mock.Received) Assert.Contains(mock.Received, c => c is ConfigurationGet { Parameter: 101 }); // read first
        lock (sets) Assert.All(sets.Where(s => s.Parameter is 101 or 111), s => Assert.Equal(4, s.ValueSize));
        Assert.All(handler.Recommendations.Where(r => r.Parameter == 101), r => Assert.True(r.Applied));
    }

    [Fact]
    public async Task A_recommended_wake_up_interval_is_written_with_the_controller_as_target()
    {
        var repo = new DeviceRepository();
        Assert.True(repo.Add("""
            { "id": "test/sleepy", "manufacturer": "Test", "name": "Sleepy", "match": [ { "manufacturerId": "0x1234" } ],
              "values": [ { "value": { "cc": "WakeUp", "property": "wakeUpInterval" }, "recommended": { "value": 300, "reason": "r" } } ] }
            """), string.Join("; ", repo.Errors));
        await using var rig = await StartAsync(repository: repo);
        var mock = rig.Network.Add(new MockNode(9)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.WakeUp],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x1234, 1, 1)],
                WakeUpIntervalGet => [new WakeUpIntervalReport(3600, (byte)MockNetwork.ControllerId)],
                _ => [],
            },
        });
        (await rig.Driver.InterviewNodeAsync(9)).ThrowIfFailure();
        var handler = (DeviceFileHandler)rig.Driver.Nodes[9].Device!;
        var setting = Assert.Single(handler.Recommendations);
        Assert.False(setting.Applied);

        var results = await handler.ApplyRecommendedAsync();
        Assert.True(Assert.Single(results).Success);
        lock (mock.Frames) Assert.Contains(mock.Frames, f => f.SequenceEqual(new byte[] { 0x84, 0x04, 0x00, 0x01, 0x2C, (byte)MockNetwork.ControllerId }));
        Assert.True(Assert.Single(handler.Recommendations).Applied);
    }
}
