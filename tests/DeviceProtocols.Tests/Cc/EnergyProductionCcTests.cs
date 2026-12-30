using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class EnergyProductionCcTests
{
    [Fact]
    public void Get_matches_the_parameter()
    {
        var get = new EnergyProductionGet(0x01);
        Assert.Equal("900201", CcTest.Hex(get));
        Assert.Equal(3, CcTest.Parse<EnergyProductionGet>("900203").Parameter);
        Assert.True(get.IsExpectedReport(CcTest.Parse<EnergyProductionReport>("9003010A3039")));
        Assert.False(get.IsExpectedReport(CcTest.Parse<EnergyProductionReport>("9003000A3039")));
    }

    [Fact]
    public void Report_values_and_units()
    {
        // Production Total, 1234.5 Wh: precision 1, scale 0, size 2 → 0x22 3039
        var report = CcTest.Parse<EnergyProductionReport>("900301223039");
        Assert.Equal(1, report.Parameter);
        Assert.Equal(1234.5, report.ProductionValue);
        Assert.Equal("Wh", report.Unit);
        var update = report.GetValues().Single();
        Assert.Equal(EnergyProductionCc.ProductionValue(1), update.Id);
        Assert.Equal(1234.5, update.Value);
        Assert.Equal("Production Total", update.Metadata!.Label);
        Assert.Equal("Wh", update.Metadata.Unit);
        Assert.False(update.Metadata.Writeable);
        Assert.Equal("900301223039", CcTest.Hex(report));

        Assert.Equal("hours", CcTest.Parse<EnergyProductionReport>("9003030905").Unit);
        Assert.Equal("seconds", EnergyProductionCc.ScaleUnit(3, 0));
        Assert.Equal("W", EnergyProductionCc.ScaleUnit(0, 0));
        Assert.Equal("unknown", EnergyProductionCc.ScaleUnit(0, 1));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("900300").Reason);
    }

    [Fact]
    public async Task Interview_queries_all_parameters()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.EnergyProduction, 1, get => get is EnergyProductionGet g ? $"90030{g.Parameter}0105" : null);
        Assert.True((await EnergyProductionCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(["900200", "900201", "900202", "900203"], ctx.SentHex());
        Assert.Equal(5.0, ctx.Values[EnergyProductionCc.ProductionValue(3)]);
    }

    [Fact]
    public void Poll_hook_uses_the_property_key()
    {
        var def = CcRegistry.Get(CommandClasses.EnergyProduction)!;
        Assert.Equal(1, def.ImplementedVersion);
        Assert.Null(def.SetValue);
        Assert.Equal(2, Assert.IsType<EnergyProductionGet>(def.PollValue!(EnergyProductionCc.ProductionValue(2))).Parameter);
        Assert.Null(def.PollValue(new ValueId(CommandClasses.EnergyProduction, 0, "value")));
    }
}
