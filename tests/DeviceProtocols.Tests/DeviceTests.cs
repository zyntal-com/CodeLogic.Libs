using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Catalog.Aeotec;
using CL.DeviceProtocols.Catalog.Everspring;
using CL.DeviceProtocols.Catalog.Telldus;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using DeviceProtocols.Tests.Mocks;
using static DeviceProtocols.Tests.DeviceHandlerTests;

namespace DeviceProtocols.Tests;

/// <summary>The devices of CL.DeviceProtocols.Catalog, and what every device has: settings and functions.</summary>
public class DeviceTests
{
    /// <summary>The devices written by hand; <see cref="DeviceCatalogTests"/> checks the others.</summary>
    public static TheoryData<string> Ids =>
        ["aeotec/zw100", "danfoss/lc-13", "everspring/ac301", "everspring/an179", "telldus/tzwp-102", "wintop/mini-keypad-rfid"];

    // ── The collection ─────────────────────────────────────────────────────

    /// <summary>What a reader of device files would check: here for the devices written by hand.</summary>
    [Theory]
    [MemberData(nameof(Ids))]
    public void Every_device_is_complete_and_its_settings_make_sense(string id)
    {
        var device = DeviceCatalogTests.Devices.Single(d => d.Info.Id == id);
        Assert.False(string.IsNullOrWhiteSpace(device.Info.Manufacturer));
        Assert.NotNull(device.Info.Category);
        Assert.NotEqual(DeviceClassStatus.Generated, device.Info.Status);
        foreach (var s in device.Settings.Defined)
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Description), s.Name);
            if (s.Recommended is not { } r || s.Range is not { } range) continue;
            Assert.False(s.IsReadOnly, s.Name);
            var (min, max) = range;
            var value = Convert.ToInt64(r.Value);
            Assert.True(s.Options.ContainsKey(value) || (!s.OnlyOptions && value >= min && value <= max), $"{s}: {value} cannot be set");
        }
    }

    [Fact]
    public void Settings_depend_on_the_firmware()
    {
        var all = new MultiSensor6Settings().Defined.Where(s => s.Name == "TemperatureChangeThreshold").Select(s => (ZWaveParameter)s.Addresses[0]).ToList();
        Assert.Equal(0xFFFF, Assert.Single(all, p => p.AppliesTo(new DeviceTraits(null, new Version(1, 6)))).BitMask);
        Assert.Equal(0xFFFF0000, Assert.Single(all, p => p.AppliesTo(new DeviceTraits(null, new Version(1, 10)))).BitMask);
        Assert.DoesNotContain(all, p => p.AppliesTo(default));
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
        Assert.True(plug.As<ISwitch>()!.IsOn);
        Assert.Equal(["resetEnergy", "turnOn", "turnOff"], plug.Functions.Select(f => f.Name));

        Assert.Equal("It is off.", (await plug.Functions["TurnOff"].InvokeAsync()).ValueOrThrow().Message);
        lock (mock.Received) Assert.Contains(mock.Received, c => c is BinarySwitchSet { TargetValue: false });
        (await plug.As<ISwitch>()!.TurnOnAsync()).ThrowIfFailure();
        lock (mock.Received) Assert.Contains(mock.Received, c => c is BinarySwitchSet { TargetValue: true });
        (await plug.RunAsync("resetEnergy")).ThrowIfFailure();
        lock (mock.Received) Assert.Contains(mock.Received, c => c is MeterReset);
    }

    [Fact]
    public void A_name_can_only_be_used_once()
    {
        Assert.Throws<ArgumentException>(() => new TestSettings(new DeviceSetting("A", new ZWaveParameter(1)) { Label = "a" }, new DeviceSetting("a", new ZWaveParameter(2)) { Label = "b" }));
        _ = new TestSettings(new DeviceSetting("A", new ZWaveParameter(1) { FirmwareMax = new(1, 9) }) { Label = "a" }, new DeviceSetting("A", new ZWaveParameter(1) { FirmwareMin = new(2, 0) }) { Label = "b" });
    }

    private sealed class MyPlug : TZWP102
    {
        public override TZWP102Info Info { get; } = new TreeInfo();

        private sealed class TreeInfo : TZWP102Info
        {
            public TreeInfo() => Name = "Christmas tree";
        }
    }

    [Fact]
    public async Task An_application_can_derive_from_a_device_and_wins_over_the_collection()
    {
        await using var rig = await StartAsync(() => [new("mine/tree", "Mine", () => new MyPlug(), new ZWaveConnection([new(0x0176, 0x0003, 0x0003)]))]);
        rig.Network.Add(Plug(11, []));
        (await rig.Driver.InterviewNodeAsync(11)).ThrowIfFailure();
        var plug = Assert.IsType<MyPlug>(rig.Driver.GetDevice(11).ValueOrThrow());
        Assert.Equal("Telldus Christmas tree", plug.Info.FullName);
        Assert.True(plug.As<ISwitch>()!.IsOn);
    }

    [Fact]
    public async Task Devices_are_unknown_until_they_are_known()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(Plug(11, []));
        var node = rig.Driver.GetOrAddNode(11);
        var unknown = Assert.IsType<UnknownDevice>(rig.Driver.GetDevice(11).ValueOrThrow());
        Assert.Same(unknown, rig.Driver.GetDevice(11).ValueOrThrow());
        Assert.Equal("Node 11", unknown.Info.FullName);
        node.SetMetadata(ConfigurationCc.ParamValue(9), ValueMetadata.Number("Delay", 0, 10));
        Assert.Equal("Delay", unknown.Settings["parameter9"].Label);

        (await rig.Driver.InterviewNodeAsync(11)).ThrowIfFailure();
        Assert.IsType<TZWP102>(rig.Driver.GetDevice(11).ValueOrThrow());
    }
}
