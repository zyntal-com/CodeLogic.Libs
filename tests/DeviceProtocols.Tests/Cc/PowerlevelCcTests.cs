using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Byte vectors from zwave-js packages/zwave-js/src/lib/test/cc/PowerlevelCC.test.ts.
public class PowerlevelCcTests
{
    [Fact]
    public void Get_serializes() => Assert.Equal("7302", CcTest.Hex(new PowerlevelGet()));

    [Fact]
    public void Set_serializes_the_timeout_only_for_reduced_power()
    {
        Assert.Equal("73010000", CcTest.Hex(new PowerlevelSet(Powerlevel.NormalPower)));
        Assert.Equal("73010000", CcTest.Hex(new PowerlevelSet(Powerlevel.NormalPower, 50)));
        Assert.Equal("73010132", CcTest.Hex(new PowerlevelSet(Powerlevel.Minus1dBm, 50)));
        Assert.Throws<ArgumentException>(() => new PowerlevelSet(Powerlevel.Minus1dBm));
        Assert.Throws<ArgumentException>(() => new PowerlevelSet(Powerlevel.Minus1dBm, 0));
        Assert.Equal(Powerlevel.Minus2dBm, CcTest.Parse<PowerlevelSet>("73010214").Powerlevel);
    }

    [Fact]
    public void Report_ignores_the_timeout_at_normal_power()
    {
        var normal = CcTest.Parse<PowerlevelReport>("73030032");
        Assert.Equal(Powerlevel.NormalPower, normal.Powerlevel);
        Assert.Null(normal.Timeout);

        var reduced = CcTest.Parse<PowerlevelReport>("73030332");
        Assert.Equal(Powerlevel.Minus3dBm, reduced.Powerlevel);
        Assert.Equal((byte)50, reduced.Timeout);
        Assert.True(new PowerlevelGet().IsExpectedReport(reduced));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("730303").Reason);
    }

    [Fact]
    public void Test_node_commands()
    {
        Assert.Equal("73040C05012C", CcTest.Hex(new PowerlevelTestNodeSet(12, Powerlevel.Minus5dBm, 300)));
        var set = CcTest.Parse<PowerlevelTestNodeSet>("73040C05012C");
        Assert.Equal(((byte)12, Powerlevel.Minus5dBm, (ushort)300), (set.TestNodeId, set.Powerlevel, set.TestFrameCount));
        Assert.Equal("7305", CcTest.Hex(new PowerlevelTestNodeGet()));

        var report = CcTest.Parse<PowerlevelTestNodeReport>("73060C01012C");
        Assert.Equal(12, report.TestNodeId);
        Assert.Equal(PowerlevelTestStatus.Success, report.Status);
        Assert.Equal(300, report.AcknowledgedFrames);
        Assert.True(new PowerlevelTestNodeGet().IsExpectedReport(report));
    }

    [Fact]
    public void Test_node_report_rejects_invalid_statuses() =>
        Assert.NotNull(CcTest.Parse<UnknownCommand>("73060CBE0000").Reason);

    [Fact]
    public void Unsupported_command_is_unknown() => CcTest.Parse<UnknownCommand>("73FF");

    [Fact]
    public void Has_no_interview_or_values()
    {
        var def = CcRegistry.Get(CommandClasses.Powerlevel)!;
        Assert.Null(def.Interviewer);
        Assert.Null(def.SetValue);
        Assert.Equal(1, def.ImplementedVersion);
    }
}
