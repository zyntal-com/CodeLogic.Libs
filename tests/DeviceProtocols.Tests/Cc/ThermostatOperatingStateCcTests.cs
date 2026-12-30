using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Vectors from zwave-js packages/zwave-js/src/lib/test/cc/ThermostatOperatingStateCC.test.ts.
public class ThermostatOperatingStateCcTests
{
    [Fact]
    public void Get_and_report()
    {
        Assert.Equal("4202", CcTest.Hex(new ThermostatOperatingStateGet()));
        var report = CcTest.Parse<ThermostatOperatingStateReport>("420302");
        Assert.Equal(2, report.State);
        Assert.True(new ThermostatOperatingStateGet().IsExpectedReport(report));
        Assert.Equal(7, CcTest.Parse<ThermostatOperatingStateReport>("420307").State); // V2-only state
        Assert.Equal("420301", CcTest.Hex(new ThermostatOperatingStateReport(1)));

        var update = report.GetValues().Single();
        Assert.Equal(ThermostatOperatingStateCc.State(), update.Id);
        Assert.Equal(2, update.Value);
        Assert.False(update.Metadata!.Writeable);
        Assert.Equal("Operating state", update.Metadata.Label);
        Assert.Equal("3rd Stage Aux Heat", update.Metadata.States![0x0B]);
    }

    [Fact]
    public void Report_rejects_invalid_states()
    {
        Assert.NotNull(CcTest.Parse<UnknownCommand>("42030C").Reason);
        Assert.IsType<UnknownCommand>(CcTest.Parse<UnknownCommand>("42FF"));
    }

    [Fact]
    public void Logging_supported_get_and_report()
    {
        Assert.Equal("4201", CcTest.Hex(new ThermostatOperatingStateLoggingSupportedGet()));
        var report = CcTest.Parse<ThermostatOperatingStateLoggingSupportedReport>("420406");
        Assert.Equal([1, 2], report.SupportedLoggingTypes);
        // Bit 0 (Idle) is ignored.
        Assert.Equal([1], CcTest.Parse<ThermostatOperatingStateLoggingSupportedReport>("420403").SupportedLoggingTypes);
        Assert.Equal("420406", CcTest.Hex(new ThermostatOperatingStateLoggingSupportedReport([0, 1, 2])));
    }

    [Fact]
    public void Logging_get_and_report()
    {
        var get = new ThermostatOperatingStateLoggingGet([1, 2]);
        Assert.Equal("420506", CcTest.Hex(get));
        Assert.Equal([1, 2], CcTest.Parse<ThermostatOperatingStateLoggingGet>("420506").RequestedStates);

        var report = CcTest.Parse<ThermostatOperatingStateLoggingReport>("42060001051E080002020F032D");
        Assert.True(get.IsExpectedReport(report));
        Assert.Equal(0, report.ReportsToFollow);
        Assert.Equal(2, report.LoggingData.Count);
        Assert.Equal(new ThermostatOperatingStateLoggingData(5, 30, 8, 0), report.LoggingData[1]);
        Assert.Equal(new ThermostatOperatingStateLoggingData(2, 15, 3, 45), report.LoggingData[2]);

        // Reserved bits of the state type are masked.
        Assert.True(CcTest.Parse<ThermostatOperatingStateLoggingReport>("420600F101020304").LoggingData.ContainsKey(1));

        var single = new ThermostatOperatingStateLoggingReport(0, new Dictionary<int, ThermostatOperatingStateLoggingData>
        {
            [1] = new(5, 30, 8, 0),
        });
        Assert.Equal("42060001051E0800", CcTest.Hex(single));
    }

    [Fact]
    public void Logging_reports_merge_partials()
    {
        var first = CcTest.Parse<ThermostatOperatingStateLoggingReport>("42060101051E0800");
        Assert.Equal(1, first.ReportsToFollow);
        var last = CcTest.Parse<ThermostatOperatingStateLoggingReport>("42060002020F032D");
        var merged = last.MergePartials([first]);
        Assert.Equal([1, 2], merged.LoggingData.Keys.Order());
        Assert.Equal(2, merged.NodeId);
    }

    [Fact]
    public async Task Interview_and_hooks()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.ThermostatOperatingState, 2, _ => "420301");
        Assert.True((await ThermostatOperatingStateCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(["4202"], ctx.SentHex());
        Assert.Equal(1, ctx.Values[ThermostatOperatingStateCc.State()]);

        var def = CcRegistry.Get(CommandClasses.ThermostatOperatingState)!;
        Assert.Equal(2, def.ImplementedVersion);
        Assert.Null(def.SetValue);
        Assert.IsType<ThermostatOperatingStateGet>(def.PollValue!(ThermostatOperatingStateCc.State()));
        Assert.Null(def.PollValue(new ValueId(CommandClasses.ThermostatOperatingState, 0, "other")));
    }
}
