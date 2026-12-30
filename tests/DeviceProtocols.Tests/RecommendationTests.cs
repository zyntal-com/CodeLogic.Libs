using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Catalog.Telldus;
using DeviceProtocols.Tests.Mocks;
using static DeviceProtocols.Tests.DeviceHandlerTests;

namespace DeviceProtocols.Tests;

/// <summary>
/// Recommended settings: the devices of CL.DeviceProtocols.Catalog that have them, and applying only what is not in place yet.
/// </summary>
public class RecommendationTests
{
    [Theory]
    [InlineData("aeotec/zw100", 8)]
    [InlineData("telldus/tzwp-102", 4)]
    [InlineData("everspring/ac301", 1)]
    [InlineData("danfoss/lc-13", 1)]
    [InlineData("everspring/an179", 2)]
    [InlineData("wintop/mini-keypad-rfid", 2)]
    public void Devices_recommend_settings_with_a_reason(string id, int count)
    {
        var device = DeviceCatalogTests.Devices.Single(d => d.Info.Id == id);
        var recommended = device.Settings.Defined.Select(s => s.Recommended).OfType<Recommendation>().ToList();
        Assert.Equal(count, recommended.Count);
        Assert.All(recommended, r => Assert.False(string.IsNullOrWhiteSpace(r.Reason)));
    }

    [Fact]
    public void Settings_with_options_and_other_numbers_tell_the_page_both()
    {
        static ValueMetadata Of(DeviceSetting s) => ZWaveLink.MetadataOf(s, Assert.IsType<ZWaveParameter>(s.Address));
        var voltage = Of(new TZWP102Settings().VoltageReportInterval);
        Assert.True(voltage.AllowManualEntry);
        Assert.Equal("Disabled", voltage.States![0]);
        Assert.Equal((0d, 2678400d), (voltage.Min, voltage.Max));
        Assert.False(Of(new TZWP102Settings().OvercurrentProtection).AllowManualEntry);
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
        var device = Assert.IsType<TZWP102>(rig.Driver.GetDevice(11).ValueOrThrow());

        Assert.Equal([3, 16, 101, 102], device.Recommended.Select(Number).Order());
        Assert.Equal([3], device.Recommended.Where(r => r.IsAsRecommended).Select(Number));
        Assert.Equal(new Recommendation(10, "The power follows the load within 10 W."), device.Recommended.Single(r => Number(r) == 16).Recommended);

        var written = await device.ApplyRecommendedAsync();
        Assert.All(written, r => Assert.True(r.Result.IsSuccess, r.Result.Error?.Message));
        Assert.Equal(3, written.Count);
        lock (mock.Received)
        {
            var sets = mock.Received.OfType<ConfigurationSet>().ToList();
            Assert.Equal([16, 101, 102], sets.Select(s => s.Parameter).Order());
            Assert.Equal(10, sets.Single(s => s.Parameter == 16).Value);
            Assert.Equal(300, sets.Single(s => s.Parameter == 101).Value);
            Assert.Equal(4, sets.Single(s => s.Parameter == 101).ValueSize); // the parameter's size, not the smallest
            Assert.Equal(2, sets.Single(s => s.Parameter == 16).ValueSize);
        }
        Assert.All(device.Recommended, r => Assert.True(r.IsAsRecommended));
        Assert.Empty(await device.ApplyRecommendedAsync());

        static int Number(DeviceSetting s) => ((ZWaveParameter)s.Address!).Number;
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
        var device = node.Device!;
        // As on a network interviewed before device files existed: the bit fields were never read.
        foreach (var mask in new long[] { 0x01, 0x10, 0x20, 0x40, 0x80 }) node.SetValue(ConfigurationCc.ParamValue(101, mask), null);
        lock (mock.Received) mock.Received.Clear();

        var results = await device.ApplyRecommendedAsync();
        Assert.All(results, r => Assert.True(r.Result.IsSuccess, r.Result.Error?.Message));
        Assert.Equal(0xF1, p101); // battery, UV, temperature, humidity and light
        lock (mock.Received) Assert.Contains(mock.Received, c => c is ConfigurationGet { Parameter: 101 }); // read first
        lock (sets) Assert.All(sets.Where(s => s.Parameter is 101 or 111), s => Assert.Equal(4, s.ValueSize));
        Assert.All(device.Recommended.Where(r => r.Address is ZWaveParameter { Number: 101 }), r => Assert.True(r.IsAsRecommended));
    }

    private sealed class Sleepy : TestDevice
    {
        public override DeviceSettings Settings { get; } =
            new TestSettings(new DeviceSetting("WakeUpInterval", new ZWaveValue(WakeUpCc.WakeUpInterval)) { Label = "Wake up interval", Recommended = new(300, "r") });
    }

    [Fact]
    public async Task A_recommended_wake_up_interval_is_written_with_the_controller_as_target()
    {
        await using var rig = await StartAsync(TestDevice.For(() => new Sleepy()));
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
        var device = rig.Driver.Nodes[9].Device!;
        Assert.False(Assert.Single(device.Recommended).IsAsRecommended);

        var results = await device.ApplyRecommendedAsync();
        Assert.True(Assert.Single(results).Result.IsSuccess);
        lock (mock.Frames) Assert.Contains(mock.Frames, f => f.SequenceEqual(new byte[] { 0x84, 0x04, 0x00, 0x01, 0x2C, (byte)MockNetwork.ControllerId }));
        Assert.True(Assert.Single(device.Recommended).IsAsRecommended);
    }
}
