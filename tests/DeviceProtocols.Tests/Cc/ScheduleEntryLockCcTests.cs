using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// zwave-js has no byte-level tests for this CC; the vectors are spec-derived.
public class ScheduleEntryLockCcTests
{
    [Fact]
    public void Enable_commands()
    {
        Assert.Equal("4E010301", CcTest.Hex(new ScheduleEntryLockEnableSet(3, true)));
        Assert.Equal("4E0200", CcTest.Hex(new ScheduleEntryLockEnableAllSet(false)));
        var e = CcTest.Parse<ScheduleEntryLockEnableSet>("4E010301");
        Assert.Equal(3, e.UserId);
        Assert.True(e.Enabled);
        Assert.True(CcTest.Parse<ScheduleEntryLockEnableAllSet>("4E0201").Enabled);
    }

    [Fact]
    public void Supported_report_v1_and_v3()
    {
        Assert.Equal("4E09", CcTest.Hex(new ScheduleEntryLockSupportedGet()));
        var v1 = CcTest.Parse<ScheduleEntryLockSupportedReport>("4E0A0705");
        Assert.Null(v1.NumDailyRepeatingSlots);
        Assert.Equal(2, CcTest.Values(v1).Count);
        Assert.Equal(7, CcTest.Values(v1)[ScheduleEntryLockCc.NumWeekDaySlots()]);
        Assert.Equal(5, CcTest.Values(v1)[ScheduleEntryLockCc.NumYearDaySlots()]);

        var v3 = CcTest.Parse<ScheduleEntryLockSupportedReport>("4E0A070502");
        Assert.Equal(2, CcTest.Values(v3)[ScheduleEntryLockCc.NumDailyRepeatingSlots()]);
        Assert.Equal("4E0A070502", CcTest.Hex(v3));
    }

    [Fact]
    public void Week_day_schedule()
    {
        var s = new ScheduleEntryLockWeekDaySchedule(ScheduleEntryLockWeekday.Monday, 8, 30, 17, 0);
        Assert.Equal("4E0301020301081E1100", CcTest.Hex(new ScheduleEntryLockWeekDayScheduleSet(2, 3, s)));
        Assert.Equal("4E03000203FFFFFFFFFF", CcTest.Hex(new ScheduleEntryLockWeekDayScheduleSet(2, 3, null)));
        Assert.Equal(s, CcTest.Parse<ScheduleEntryLockWeekDayScheduleSet>("4E0301020301081E1100").Schedule);
        var erase = CcTest.Parse<ScheduleEntryLockWeekDayScheduleSet>("4E03000203");
        Assert.Null(erase.Schedule);
        Assert.Equal(ScheduleEntryLockSetAction.Erase, erase.Action);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("4E03020203").Reason); // invalid action

        var get = new ScheduleEntryLockWeekDayScheduleGet(2, 3);
        Assert.Equal("4E040203", CcTest.Hex(get));
        Assert.Equal(3, CcTest.Parse<ScheduleEntryLockWeekDayScheduleGet>("4E040203").SlotId);
        var report = CcTest.Parse<ScheduleEntryLockWeekDayScheduleReport>("4E05020301081E1100");
        Assert.Equal(s, report.Schedule);
        Assert.True(get.IsExpectedReport(report));
        var key = ScheduleEntryLockCc.Schedule(ScheduleEntryLockScheduleKind.WeekDay, 2, 3);
        Assert.Equal(Cch.Key(0x0203), key.PropertyKey);
        Assert.Equal(s, CcTest.Values(report)[key]);
        Assert.Equal("4E05020301081E1100", CcTest.Hex(report));

        var empty = CcTest.Parse<ScheduleEntryLockWeekDayScheduleReport>("4E050203FFFFFFFFFF");
        Assert.Null(empty.Schedule);
        Assert.Equal(false, CcTest.Values(empty)[key]);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("4E05020307081E1100").Reason); // weekday 7

        s.Validate();
        Assert.Throws<ArgumentException>(() => new ScheduleEntryLockWeekDaySchedule(ScheduleEntryLockWeekday.Monday, 9, 0, 9, 0).Validate());
    }

    [Fact]
    public void Year_day_schedule()
    {
        var s = new ScheduleEntryLockYearDaySchedule(24, 1, 15, 8, 0, 24, 2, 1, 18, 30);
        const string set = "4E06010102" + "18010F0800" + "180201121E";
        Assert.Equal(set, CcTest.Hex(new ScheduleEntryLockYearDayScheduleSet(1, 2, s)));
        Assert.Equal(s, CcTest.Parse<ScheduleEntryLockYearDayScheduleSet>(set).Schedule);
        Assert.Equal("4E06000102" + "FFFFFFFFFFFFFFFFFFFF", CcTest.Hex(new ScheduleEntryLockYearDayScheduleSet(1, 2, null)));

        Assert.Equal("4E070102", CcTest.Hex(new ScheduleEntryLockYearDayScheduleGet(1, 2)));
        var report = CcTest.Parse<ScheduleEntryLockYearDayScheduleReport>("4E080102" + "18010F0800" + "180201121E");
        Assert.Equal(s, report.Schedule);
        Assert.Equal(s, CcTest.Values(report)[ScheduleEntryLockCc.Schedule(ScheduleEntryLockScheduleKind.YearDay, 1, 2)]);
        Assert.Null(CcTest.Parse<ScheduleEntryLockYearDayScheduleReport>("4E080102" + "FFFFFFFFFFFFFFFFFFFF").Schedule);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("4E080102" + "180D0F0800" + "180201121E").Reason); // month 13

        s.Validate();
        Assert.Throws<ArgumentException>(() => (s with { StopYear = 23 }).Validate());
    }

    [Fact]
    public void Daily_repeating_schedule()
    {
        var s = new ScheduleEntryLockDailyRepeatingSchedule([ScheduleEntryLockWeekday.Sunday, ScheduleEntryLockWeekday.Saturday], 7, 0, 2, 30);
        Assert.Equal("4E10010101410700021E", CcTest.Hex(new ScheduleEntryLockDailyRepeatingScheduleSet(1, 1, s)));
        Assert.Equal("4E10000101FFFFFFFFFF", CcTest.Hex(new ScheduleEntryLockDailyRepeatingScheduleSet(1, 1, null)));
        Assert.Equal(s, CcTest.Parse<ScheduleEntryLockDailyRepeatingScheduleSet>("4E10010101410700021E").Schedule);

        Assert.Equal("4E0E0101", CcTest.Hex(new ScheduleEntryLockDailyRepeatingScheduleGet(1, 1)));
        var report = CcTest.Parse<ScheduleEntryLockDailyRepeatingScheduleReport>("4E0F0101410700021E");
        Assert.Equal(s, report.Schedule);
        Assert.Equal(s, CcTest.Values(report)[ScheduleEntryLockCc.Schedule(ScheduleEntryLockScheduleKind.DailyRepeating, 1, 1)]);
        Assert.Equal("4E0F0101410700021E", CcTest.Hex(report));

        var empty = CcTest.Parse<ScheduleEntryLockDailyRepeatingScheduleReport>("4E0F01010000000000");
        Assert.Null(empty.Schedule);
        Assert.Equal(false, CcTest.Values(empty)[ScheduleEntryLockCc.Schedule(ScheduleEntryLockScheduleKind.DailyRepeating, 1, 1)]);
        Assert.Equal("4E0F01010000000000", CcTest.Hex(empty));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("4E0F0101411800021E").Reason); // hour 24
    }

    [Theory]
    [InlineData(60, 120, "01003C")]
    [InlineData(-300, -240, "85003C")]
    [InlineData(330, 330, "051E00")]
    [InlineData(60, 0, "0100BC")]
    public void Time_offset(int standard, int dst, string payload)
    {
        Assert.Equal("4E0D" + payload, CcTest.Hex(new ScheduleEntryLockTimeOffsetSet(standard, dst)));
        var report = CcTest.Parse<ScheduleEntryLockTimeOffsetReport>("4E0C" + payload);
        Assert.Equal(standard, report.StandardOffset);
        Assert.Equal(dst, report.DstOffset);
        Assert.Equal("4E0C" + payload, CcTest.Hex(report));
        Assert.Equal(dst, CcTest.Parse<ScheduleEntryLockTimeOffsetSet>("4E0D" + payload).DstOffset);
    }

    [Fact]
    public void Time_offset_get_and_invalid_timezone()
    {
        Assert.Equal("4E0B", CcTest.Hex(new ScheduleEntryLockTimeOffsetGet()));
        Assert.True(new ScheduleEntryLockTimeOffsetGet().IsExpectedReport(CcTest.Parse<ScheduleEntryLockTimeOffsetReport>("4E0C01003C")));
        Assert.Throws<ArgumentException>(() => CcTest.Hex(new ScheduleEntryLockTimeOffsetSet(24 * 60, 0)));
        Assert.Throws<ArgumentException>(() => CcTest.Hex(new ScheduleEntryLockTimeOffsetSet(0, 200)));
        var (std, dst) = ScheduleEntryLockCc.GetLocalTimezone();
        Assert.True(dst >= std);
    }

    [Fact]
    public void Cached_values_after_set()
    {
        var all = ScheduleEntryLockCc.CachedValuesAfterSet(new ScheduleEntryLockEnableAllSet(true), supportedUsers: 3).ToList();
        Assert.Equal(3, all.Count);
        Assert.Equal(ScheduleEntryLockCc.UserEnabled(3), all[2].Id);

        var s = new ScheduleEntryLockWeekDaySchedule(ScheduleEntryLockWeekday.Friday, 1, 0, 2, 0);
        var set = ScheduleEntryLockCc.CachedValuesAfterSet(new ScheduleEntryLockWeekDayScheduleSet(4, 1, s) { EndpointIndex = 1 })
            .ToDictionary(v => v.Id, v => v.Value);
        Assert.Equal(true, set[ScheduleEntryLockCc.UserEnabled(4, 1)]);
        Assert.Equal((int)ScheduleEntryLockScheduleKind.WeekDay, set[ScheduleEntryLockCc.ScheduleKind(4, 1)]);
        Assert.Equal(s, set[ScheduleEntryLockCc.Schedule(ScheduleEntryLockScheduleKind.WeekDay, 4, 1, 1)]);

        var erase = ScheduleEntryLockCc.CachedValuesAfterSet(new ScheduleEntryLockYearDayScheduleSet(4, 1, null)).ToList();
        Assert.Equal(false, Assert.Single(erase).Value);
        Assert.Equal(Cch.Key((1 << 16) | (4 << 8) | 1), erase[0].Id.PropertyKey);

        Assert.Throws<ArgumentException>(() => ScheduleEntryLockCc.ValidateSlot(ScheduleEntryLockScheduleKind.WeekDay, 0, 5));
        ScheduleEntryLockCc.ValidateSlot(ScheduleEntryLockScheduleKind.WeekDay, 5, 5);
    }

    [Fact]
    public void Definition_has_no_set_or_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.ScheduleEntryLock)!;
        Assert.Equal(3, def.ImplementedVersion);
        Assert.Null(def.SetValue);
        Assert.Null(def.PollValue);
        Assert.NotNull(def.Interviewer);
    }
}
