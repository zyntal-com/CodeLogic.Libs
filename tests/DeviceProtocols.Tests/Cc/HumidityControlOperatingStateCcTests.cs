using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Vectors from zwave-js packages/zwave-js/src/lib/test/cc/HumidityControlOperatingStateCC.test.ts.
public class HumidityControlOperatingStateCcTests
{
    [Fact]
    public void Get_and_report()
    {
        Assert.Equal("6E01", CcTest.Hex(new HumidityControlOperatingStateGet()));
        var report = CcTest.Parse<HumidityControlOperatingStateReport>("6E0201");
        Assert.True(new HumidityControlOperatingStateGet().IsExpectedReport(report));
        Assert.Equal(1, report.State);
        var update = report.GetValues().Single();
        Assert.Equal(HumidityControlOperatingStateCc.State(), update.Id);
        Assert.Equal(1, update.Value);
        Assert.Equal("Humidity control operating state", update.Metadata!.Label);
        Assert.False(update.Metadata.Writeable);
        Assert.Equal("De-humidifying", update.Metadata.States![2]);
        Assert.Equal(2, CcTest.Parse<HumidityControlOperatingStateReport>("6E02F2").State);
        Assert.Equal("6E0202", CcTest.Hex(new HumidityControlOperatingStateReport(2)));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("6E02").Reason);
    }

    [Fact]
    public async Task Interview_and_hooks()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.HumidityControlOperatingState, 1, _ => "6E0200");
        Assert.True((await HumidityControlOperatingStateCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(["6E01"], ctx.SentHex());
        Assert.Equal(0, ctx.Values[HumidityControlOperatingStateCc.State()]);

        var def = CcRegistry.Get(CommandClasses.HumidityControlOperatingState)!;
        Assert.Equal(1, def.ImplementedVersion);
        Assert.Null(def.SetValue);
        Assert.IsType<HumidityControlOperatingStateGet>(def.PollValue!(HumidityControlOperatingStateCc.State()));
    }
}
