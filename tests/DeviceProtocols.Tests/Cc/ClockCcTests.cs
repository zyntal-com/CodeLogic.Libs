using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class ClockCcTests
{
    [Fact]
    public void Set_packs_weekday_and_hour()
    {
        Assert.Equal("81042E1E", CcTest.Hex(new ClockSet(14, 30, ClockWeekday.Monday)));
        Assert.Equal("81041700", CcTest.Hex(new ClockSet(23, 0)));
        var set = CcTest.Parse<ClockSet>("8104F73B");
        Assert.Equal((ClockWeekday.Sunday, (byte)23, (byte)59), (set.Weekday, set.Hour, set.Minute));
    }

    [Fact]
    public void Get_and_report()
    {
        var get = new ClockGet();
        Assert.Equal("8105", CcTest.Hex(get));
        var report = CcTest.Parse<ClockReport>("8106A50A");
        Assert.Equal(ClockWeekday.Friday, report.Weekday);
        Assert.Equal(5, report.Hour);
        Assert.Equal(10, report.Minute);
        Assert.True(get.IsExpectedReport(report));
        Assert.Equal("8106A50A", CcTest.Hex(report));
        Assert.Empty(report.GetValues());
    }

    [Theory]
    [InlineData("81061800")] // hour 24
    [InlineData("81060A3C")] // minute 60
    [InlineData("810600")] // too short
    public void Invalid_reports_are_unknown(string hex) => Assert.NotNull(CcTest.Parse<UnknownCommand>(hex).Reason);

    [Fact]
    public async Task Interview_requests_the_clock()
    {
        var ctx = new Group2InterviewFake(CommandClasses.Clock, 1, _ => new ClockReport(ClockWeekday.Tuesday, 8, 5));
        var result = await CcRegistry.Get(CommandClasses.Clock)!.Interviewer!.InterviewAsync(ctx, default);
        Assert.True(result.IsSuccess);
        Assert.IsType<ClockGet>(Assert.Single(ctx.Sent));
        Assert.Contains("Tuesday, 08:05", ctx.LogLines.Last());
    }
}
