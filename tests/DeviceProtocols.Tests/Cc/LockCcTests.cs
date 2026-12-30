using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class LockCcTests
{
    [Fact]
    public void Set_get_and_report()
    {
        Assert.Equal("760101", CcTest.Hex(new LockSet(true)));
        Assert.Equal("760100", CcTest.Hex(new LockSet(false)));
        Assert.True(CcTest.Parse<LockSet>("760101").Locked);
        Assert.Equal("7602", CcTest.Hex(new LockGet()));

        var report = CcTest.Parse<LockReport>("760301");
        Assert.True(report.Locked);
        Assert.False(CcTest.Parse<LockReport>("7603FF").Locked); // only 1 means locked
        Assert.True(new LockGet().IsExpectedReport(report));
        var value = Assert.Single(report.GetValues());
        Assert.Equal(LockCc.Locked(), value.Id);
        Assert.Equal(true, value.Value);
        Assert.True(value.Metadata!.Writeable);
        Assert.Equal("Locked", value.Metadata.Label);
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.Lock)!;
        Assert.True(Assert.IsType<LockSet>(def.SetValue!(LockCc.Locked(), true, ValueSetOptions.None)).Locked);
        Assert.Throws<ArgumentException>(() => def.SetValue(LockCc.Locked(), 1, ValueSetOptions.None));
        Assert.Null(def.SetValue(new ValueId(CommandClasses.Lock, 0, "other"), true, ValueSetOptions.None));
        Assert.IsType<LockGet>(def.PollValue!(LockCc.Locked()));
        Assert.Null(def.CurrentValueFor);
    }

    [Fact]
    public async Task Interview_queries_the_state()
    {
        var ctx = new Group2InterviewFake(CommandClasses.Lock, 1, _ => new LockReport(true));
        Assert.True((await CcRegistry.Get(CommandClasses.Lock)!.Interviewer!.InterviewAsync(ctx, default)).IsSuccess);
        Assert.Equal(true, ctx.Values[LockCc.Locked()]);
    }
}
