using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Vectors from zwave-js packages/zwave-js/src/lib/test/cc/HumidityControlModeCC.test.ts.
public class HumidityControlModeCcTests
{
    [Fact]
    public void Set_and_get_serialize()
    {
        Assert.Equal("6D0103", CcTest.Hex(new HumidityControlModeSet(3)));
        Assert.Equal(3, CcTest.Parse<HumidityControlModeSet>("6D01F3").Mode);
        Assert.Equal("6D02", CcTest.Hex(new HumidityControlModeGet()));
        Assert.Equal("6D04", CcTest.Hex(new HumidityControlModeSupportedGet()));
    }

    [Fact]
    public void Report_sets_value_and_metadata()
    {
        var report = CcTest.Parse<HumidityControlModeReport>("6D0303");
        Assert.True(new HumidityControlModeGet().IsExpectedReport(report));
        Assert.Equal(3, report.Mode);
        var update = report.GetValues().Single();
        Assert.Equal(HumidityControlModeCc.Mode(), update.Id);
        Assert.Equal(3, update.Value);
        Assert.Equal("Humidity control mode", update.Metadata!.Label);
        Assert.Equal(4, update.Metadata.States!.Count);
        Assert.Equal("6D0303", CcTest.Hex(report));
    }

    [Fact]
    public void Supported_report_always_includes_off()
    {
        var report = CcTest.Parse<HumidityControlModeSupportedReport>("6D0509");
        Assert.True(new HumidityControlModeSupportedGet().IsExpectedReport(report));
        Assert.Equal([0, 3], report.SupportedModes);
        Assert.Equal([0, 1], CcTest.Parse<HumidityControlModeSupportedReport>("6D0502").SupportedModes);
        Assert.Equal([0, 1], (IReadOnlyList<int>)CcTest.Values(CcTest.Parse<HumidityControlModeSupportedReport>("6D0502"))[HumidityControlModeCc.SupportedModes()]!);
        Assert.Equal("6D0509", CcTest.Hex(new HumidityControlModeSupportedReport([0, 3])));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("6D05").Reason);
    }

    [Fact]
    public async Task Interview_restricts_states_and_reads_the_mode()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.HumidityControlMode, 1, get => get switch
        {
            HumidityControlModeSupportedGet => "6D0503",
            HumidityControlModeGet => "6D0301",
            _ => null,
        });
        Assert.True((await HumidityControlModeCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(["6D04", "6D02"], ctx.SentHex());
        Assert.Equal([0L, 1L], ctx.Metadata[HumidityControlModeCc.Mode()].States!.Keys.Order());
        Assert.Equal(1, ctx.Values[HumidityControlModeCc.Mode()]);

        var none = new Sg2InterviewContext(CommandClasses.HumidityControlMode, 1, _ => null);
        Assert.True((await HumidityControlModeCc.Definition.Interviewer!.InterviewAsync(none, CancellationToken.None)).IsFailure);
        Assert.Equal(["6D04"], none.SentHex());
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.HumidityControlMode)!;
        Assert.Equal(1, def.ImplementedVersion);
        Assert.Equal(2, Assert.IsType<HumidityControlModeSet>(def.SetValue!(HumidityControlModeCc.Mode(), 2, ValueSetOptions.None)).Mode);
        Assert.Throws<ArgumentException>(() => def.SetValue(HumidityControlModeCc.Mode(), true, ValueSetOptions.None));
        Assert.Null(def.SetValue(HumidityControlModeCc.SupportedModes(), 2, ValueSetOptions.None));
        Assert.IsType<HumidityControlModeGet>(def.PollValue!(HumidityControlModeCc.Mode()));
        Assert.Null(def.PollValue(HumidityControlModeCc.SupportedModes()));
    }

    [Fact]
    public void Report_restricts_the_states_to_the_stored_supported_modes()
    {
        var report = CcTest.Parse<HumidityControlModeReport>("6D0301");
        var update = report.GetValues(id => id == HumidityControlModeCc.SupportedModes() ? new[] { 0, 1 } : null).Single();
        Assert.Equal([0L, 1L], update.Metadata!.States!.Keys);
        Assert.Throws<ArgumentException>(() => HumidityControlModeCc.Definition.SetValue!(HumidityControlModeCc.Mode(), 17, ValueSetOptions.None));
    }
}
