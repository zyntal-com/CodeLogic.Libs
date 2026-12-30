using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Vectors from zwave-js packages/zwave-js/src/lib/test/cc/ThermostatFanStateCC.test.ts.
public class ThermostatFanStateCcTests
{
    [Fact]
    public void Get_and_report()
    {
        Assert.Equal("4502", CcTest.Hex(new ThermostatFanStateGet()));
        var idle = CcTest.Parse<ThermostatFanStateReport>("450300");
        Assert.Equal(0, idle.State);
        Assert.True(new ThermostatFanStateGet().IsExpectedReport(idle));

        var report = CcTest.Parse<ThermostatFanStateReport>("4503F2"); // upper nibble reserved
        Assert.Equal(2, report.State);
        var update = report.GetValues().Single();
        Assert.Equal(ThermostatFanStateCc.FanState(), update.Id);
        Assert.Equal(2, update.Value);
        Assert.Equal("Thermostat fan state", update.Metadata!.Label);
        Assert.Equal("Running high", update.Metadata.States![2]);
        Assert.Equal("450302", CcTest.Hex(new ThermostatFanStateReport(2)));
    }

    [Fact]
    public void Report_requires_exactly_one_byte()
    {
        Assert.NotNull(CcTest.Parse<UnknownCommand>("45030102").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("4503").Reason);
        Assert.Null(CcTest.Parse<UnknownCommand>("45FF").Reason);
    }

    [Fact]
    public async Task Interview_and_hooks()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.ThermostatFanState, 2, _ => "450301");
        Assert.True((await ThermostatFanStateCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(1, ctx.Values[ThermostatFanStateCc.FanState()]);

        var def = CcRegistry.Get(CommandClasses.ThermostatFanState)!;
        Assert.Equal(2, def.ImplementedVersion);
        Assert.Null(def.SetValue);
        Assert.IsType<ThermostatFanStateGet>(def.PollValue!(ThermostatFanStateCc.FanState()));
    }
}
