using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class ThermostatSetbackCcTests
{
    [Fact]
    public void Set_encodes_offsets_and_special_states()
    {
        Assert.Equal("470101FB", CcTest.Hex(new ThermostatSetbackSet(1, SetbackState.FromKelvin(-0.5))));
        Assert.Equal("47010278", CcTest.Hex(new ThermostatSetbackSet(2, SetbackState.FromKelvin(50)))); // clamped to 12 K
        Assert.Equal("47010180", CcTest.Hex(new ThermostatSetbackSet(1, SetbackState.FromKelvin(-20)))); // clamped to -12.8 K
        Assert.Equal("47010079", CcTest.Hex(new ThermostatSetbackSet(0, SetbackState.FromSpecial(SetbackSpecialState.FrostProtection))));
        Assert.Equal("4701017A", CcTest.Hex(new ThermostatSetbackSet(1, SetbackState.FromSpecial(SetbackSpecialState.EnergySaving))));

        var parsed = CcTest.Parse<ThermostatSetbackSet>("470101FB");
        Assert.Equal(1, parsed.SetbackType);
        Assert.Equal(-0.5, parsed.SetbackState.Kelvin);
    }

    [Fact]
    public void Report_decodes_states()
    {
        Assert.Equal("4702", CcTest.Hex(new ThermostatSetbackGet()));
        var report = CcTest.Parse<ThermostatSetbackReport>("47030114");
        Assert.True(new ThermostatSetbackGet().IsExpectedReport(report));
        Assert.Equal(1, report.SetbackType);
        Assert.Equal(2.0, report.SetbackState.Kelvin);
        Assert.Equal("2 K", report.SetbackState.ToString());
        // zwave-js defines no values for this CC.
        Assert.Empty(report.GetValues());

        Assert.Equal(SetbackSpecialState.Unused, CcTest.Parse<ThermostatSetbackReport>("4703027F").SetbackState.Special);
        // An unknown special value is kept as its raw number.
        Assert.Equal(123.0, CcTest.Parse<ThermostatSetbackReport>("4703007B").SetbackState.Kelvin);
        Assert.Equal("47030114", CcTest.Hex(report));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("470301").Reason);
    }

    [Fact]
    public async Task Interview_and_hooks()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.ThermostatSetback, 1, _ => "47030079");
        Assert.True((await ThermostatSetbackCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(["4702"], ctx.SentHex());
        Assert.Contains(ctx.LogLines, l => l.Contains("Frost Protection", StringComparison.Ordinal));

        var def = CcRegistry.Get(CommandClasses.ThermostatSetback)!;
        Assert.Equal(1, def.ImplementedVersion);
        Assert.Null(def.SetValue);
        Assert.IsType<ThermostatSetbackGet>(def.PollValue!(new ValueId(CommandClasses.ThermostatSetback, 0, "setbackType")));
        Assert.IsType<ThermostatSetbackGet>(def.PollValue(new ValueId(CommandClasses.ThermostatSetback, 0, "setbackState")));
        Assert.Null(def.PollValue(new ValueId(CommandClasses.ThermostatSetback, 0, "other")));
    }
}
