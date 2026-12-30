using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Time/Date vectors from zwave-js packages/zwave-js/src/lib/test/cc/TimeCC.test.ts; offsets spec-derived.
public class TimeCcTests
{
    [Fact]
    public void Time_get_and_report()
    {
        Assert.Equal("8A01", CcTest.Hex(new TimeTimeGet()));
        var cc = CcTest.Parse<TimeTimeReport>("8A020E173B");
        Assert.Equal((14, 23, 59), (cc.Hour, cc.Minute, cc.Second));
        Assert.True(new TimeTimeGet().IsExpectedReport(cc));
        // The upper bits of the hour byte (RTC failure) are ignored
        Assert.Equal(14, CcTest.Parse<TimeTimeReport>("8A02EE173B").Hour);
        Assert.Equal("8A020E173B", CcTest.Hex(cc));
    }

    [Fact]
    public void Date_get_and_report()
    {
        Assert.Equal("8A03", CcTest.Hex(new TimeDateGet()));
        var cc = CcTest.Parse<TimeDateReport>("8A0407C50A11");
        Assert.Equal((1989, 10, 17), (cc.Year, cc.Month, cc.Day));
        Assert.True(new TimeDateGet().IsExpectedReport(cc));
        Assert.Equal("8A0407C50A11", CcTest.Hex(cc));
    }

    [Theory]
    [InlineData("8A02183B00")] // hour 24
    [InlineData("8A0407C50D01")] // month 13
    [InlineData("8A0407C50A00")] // day 0
    public void Invalid_reports_are_unknown(string hex) => Assert.NotNull(CcTest.Parse<UnknownCommand>(hex).Reason);

    [Fact]
    public void Unsupported_command_is_unknown() => CcTest.Parse<UnknownCommand>("8AFF");

    [Fact]
    public void Time_offset_set_and_report()
    {
        var start = new DateTime(2026, 3, 29, 1, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 10, 25, 1, 0, 0, DateTimeKind.Utc);
        Assert.Equal("8A0501003C031D010A1901", CcTest.Hex(new TimeTimeOffsetSet(60, 120, start, end), 2));
        // Negative standard offset and negative DST delta
        Assert.Equal("8A058500BC031D010A1901", CcTest.Hex(new TimeTimeOffsetSet(-300, -360, start, end), 2));
        Assert.Throws<ArgumentException>(() => CcTest.Hex(new TimeTimeOffsetSet(24 * 60, 0, start, end), 2));
        Assert.Throws<ArgumentException>(() => CcTest.Hex(new TimeTimeOffsetSet(0, 200, start, end), 2));

        Assert.Equal("8A06", CcTest.Hex(new TimeTimeOffsetGet()));
        var report = CcTest.Parse<TimeTimeOffsetReport>("8A078500BC031D010A1901");
        Assert.Equal(-300, report.StandardOffset);
        Assert.Equal(-360, report.DstOffset);
        Assert.Equal((3, 29, 1), (report.DstStart.Month, report.DstStart.Day, report.DstStart.Hour));
        Assert.Equal((10, 25, 1), (report.DstEnd.Month, report.DstEnd.Day, report.DstEnd.Hour));
        Assert.Equal(DateTime.UtcNow.Year, report.DstStart.Year);
        Assert.True(new TimeTimeOffsetGet().IsExpectedReport(report));

        var set = CcTest.Parse<TimeTimeOffsetSet>("8A0501003C031D010A1901");
        Assert.Equal((60, 120), (set.StandardOffset, set.DstOffset));
    }

    [Fact]
    public void Timezone_round_trips()
    {
        Assert.Equal((90, 30), TimeCc.ParseTimezone([0x01, 0x1E, 0xBC]));
        Assert.Equal("011EBC", Convert.ToHexString(new PayloadWriter().WriteTimezone(90, 30).ToArray()));
    }

    [Fact]
    public void Dst_info_of_a_zone_with_dst()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var info = DstInfo.For(berlin, new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc));
        Assert.Equal(60, info.StandardOffset);
        Assert.Equal(120, info.DstOffset);
        Assert.Equal(new DateTime(2026, 3, 29, 1, 0, 0, DateTimeKind.Utc), info.StartDate);
        Assert.Equal(new DateTime(2026, 10, 25, 1, 0, 0, DateTimeKind.Utc), info.EndDate);

        // In winter the next start lies in the future
        var winter = DstInfo.For(berlin, new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2027, 3, 28, 1, 0, 0, DateTimeKind.Utc), winter.StartDate);
        Assert.Equal(new DateTime(2026, 10, 25, 1, 0, 0, DateTimeKind.Utc), winter.EndDate);
    }

    [Fact]
    public void Dst_info_of_a_zone_without_dst()
    {
        var info = DstInfo.For(TimeZoneInfo.Utc, new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(DstInfo.Default(0, 2026), info);
    }

    [Fact]
    public async Task Interview_sets_the_timezone_from_version_2()
    {
        var def = CcRegistry.Get(CommandClasses.Time)!;
        var v1 = new Group2InterviewFake(CommandClasses.Time, 1);
        Assert.True((await def.Interviewer!.InterviewAsync(v1, default)).IsSuccess);
        Assert.Empty(v1.Sent);

        var v2 = new Group2InterviewFake(CommandClasses.Time, 2);
        Assert.True((await def.Interviewer.InterviewAsync(v2, default)).IsSuccess);
        Assert.IsType<TimeTimeOffsetSet>(Assert.Single(v2.Sent));
        Assert.Equal(2, def.ImplementedVersion);
    }
}
