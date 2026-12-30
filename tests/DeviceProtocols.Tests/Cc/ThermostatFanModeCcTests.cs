using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Vectors from zwave-js packages/zwave-js/src/lib/test/cc/ThermostatFanModeCC.test.ts.
public class ThermostatFanModeCcTests
{
    [Fact]
    public void Set_serializes_mode_and_off_flag()
    {
        Assert.Equal("440104", CcTest.Hex(new ThermostatFanModeSet(0x04, false)));
        Assert.Equal("440184", CcTest.Hex(new ThermostatFanModeSet(0x04, true)));
        Assert.Equal("440104", CcTest.Hex(new ThermostatFanModeSet(0x04)));
        var parsed = CcTest.Parse<ThermostatFanModeSet>("440184");
        Assert.Equal(4, parsed.Mode);
        Assert.True(parsed.Off);
    }

    [Fact]
    public void Report_parses_off_from_version_3()
    {
        Assert.Equal("4402", CcTest.Hex(new ThermostatFanModeGet()));
        var v3 = CcTest.Parse<ThermostatFanModeReport>("440382", version: 3);
        Assert.Equal(2, v3.Mode);
        Assert.True(v3.Off);
        var values = CcTest.Values(v3);
        Assert.Equal(2, values[ThermostatFanModeCc.FanMode()]);
        Assert.Equal(true, values[ThermostatFanModeCc.TurnedOff()]);
        Assert.True(new ThermostatFanModeGet().IsExpectedReport(v3));

        // Below version 3 the off flag is not a value.
        var v1 = CcTest.Parse<ThermostatFanModeReport>("440382", version: 1);
        Assert.Null(v1.Off);
        Assert.Single(v1.GetValues());
        Assert.Equal("440382", CcTest.Hex(new ThermostatFanModeReport(2, true)));
        Assert.Equal("Thermostat fan mode", v1.GetValues().Single().Metadata!.Label);
    }

    [Fact]
    public void Supported_get_and_report()
    {
        Assert.Equal("4404", CcTest.Hex(new ThermostatFanModeSupportedGet()));
        var report = CcTest.Parse<ThermostatFanModeSupportedReport>("44050F08");
        Assert.Equal([0, 1, 2, 3, 11], report.SupportedModes);
        Assert.Equal("44050F08", CcTest.Hex(report));
        Assert.Equal([0, 1, 2, 3, 11], (IReadOnlyList<int>)CcTest.Values(report)[ThermostatFanModeCc.SupportedFanModes()]!);
    }

    [Fact]
    public async Task Interview_sets_states_and_reads_the_mode()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.ThermostatFanMode, 3, get => get switch
        {
            ThermostatFanModeSupportedGet => "440503",
            ThermostatFanModeGet => "440301",
            _ => null,
        });
        Assert.True((await ThermostatFanModeCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(["4404", "4402"], ctx.SentHex());
        Assert.Equal([0L, 1L], ctx.Metadata[ThermostatFanModeCc.FanMode()].States!.Keys.Order());
        Assert.Equal(1, ctx.Values[ThermostatFanModeCc.FanMode()]);
        Assert.Equal(false, ctx.Values[ThermostatFanModeCc.TurnedOff()]);

        var none = new Sg2InterviewContext(CommandClasses.ThermostatFanMode, 3, _ => null);
        Assert.True((await ThermostatFanModeCc.Definition.Interviewer!.InterviewAsync(none, CancellationToken.None)).IsFailure);
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.ThermostatFanMode)!;
        Assert.Equal(5, def.ImplementedVersion);
        var set = Assert.IsType<ThermostatFanModeSet>(def.SetValue!(ThermostatFanModeCc.FanMode(), 3, ValueSetOptions.None));
        Assert.Equal(3, set.Mode);
        Assert.Null(set.Off);
        var both = Assert.IsType<ThermostatFanModeSet>(def.SetValue(ThermostatFanModeCc.TurnedOff(), new ThermostatFanModeValue(3, true), ValueSetOptions.None));
        Assert.True(both.Off);
        Assert.Throws<ArgumentException>(() => def.SetValue(ThermostatFanModeCc.TurnedOff(), true, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(ThermostatFanModeCc.TurnedOff(), 1, ValueSetOptions.None));
        Assert.Null(def.SetValue(ThermostatFanModeCc.SupportedFanModes(), 1, ValueSetOptions.None));
        Assert.IsType<ThermostatFanModeGet>(def.PollValue!(ThermostatFanModeCc.FanMode()));
        Assert.IsType<ThermostatFanModeGet>(def.PollValue(ThermostatFanModeCc.TurnedOff()));
        Assert.Null(def.PollValue(ThermostatFanModeCc.SupportedFanModes()));
    }

    [Fact]
    public void Setting_one_value_keeps_the_stored_other_one()
    {
        var def = ThermostatFanModeCc.Definition;
        var stored = new ValueSetOptions
        {
            StoredValues = new Dictionary<ValueId, object?> { [ThermostatFanModeCc.FanMode(1)] = 4, [ThermostatFanModeCc.TurnedOff(1)] = true },
        };
        Assert.Equal("440183", CcTest.Hex(def.SetValue!(ThermostatFanModeCc.FanMode(1), 3, stored)!));
        Assert.Equal("440104", CcTest.Hex(def.SetValue(ThermostatFanModeCc.TurnedOff(1), false, stored)!));
        // Another endpoint's values do not count.
        Assert.Equal("440103", CcTest.Hex(def.SetValue(ThermostatFanModeCc.FanMode(), 3, stored)!));
        Assert.Throws<ArgumentException>(() => def.SetValue(ThermostatFanModeCc.TurnedOff(), true, stored));
        Assert.Throws<ArgumentException>(() => def.SetValue(ThermostatFanModeCc.FanMode(), 0x13, stored));
    }

    [Fact]
    public void Report_restricts_the_states_to_the_stored_supported_modes()
    {
        var report = CcTest.Parse<ThermostatFanModeReport>("440301", version: 3);
        var update = report.GetValues(id => id == ThermostatFanModeCc.SupportedFanModes() ? new[] { 0, 1 } : null).First();
        Assert.Equal([0L, 1L], update.Metadata!.States!.Keys);
        Assert.Equal(12, report.GetValues(_ => null).First().Metadata!.States!.Count);
    }
}
