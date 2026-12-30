using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Bytes from the tables of the Z-Wave specification, Release 2024A, sections 2.2.86 to 2.2.89.
public class ScheduleCcTests
{
    private static readonly ScheduleStart Weekdays0630 = new() { Weekdays = ScheduleWeekdays.Monday | ScheduleWeekdays.Friday, Hour = 6, Minute = 30 };

    [Fact]
    public void Requests_have_a_block_from_version_2()
    {
        Assert.Equal("5301", CcTest.Hex(new ScheduleSupportedGet(), 1));
        Assert.Equal("530102", CcTest.Hex(new ScheduleSupportedGet(2), 2));
        Assert.Equal("530405", CcTest.Hex(new ScheduleGet(5), 1));
        Assert.Equal("53040501", CcTest.Hex(new ScheduleGet(5), 2));
        Assert.Equal("5304050180", CcTest.Hex(new ScheduleGet(5, recurrence: true), 3));
        Assert.Equal("530600", CcTest.Hex(new ScheduleRemove(0), 1));
        Assert.Equal("53060000", CcTest.Hex(new ScheduleRemove(0, 0), 2));
        Assert.Equal("530703FF", CcTest.Hex(new ScheduleStateSet(3, true), 1));
        Assert.Equal("5307030001", CcTest.Hex(new ScheduleStateSet(3, false), 2));
        Assert.Equal("5308", CcTest.Hex(new ScheduleStateGet(), 1));
        Assert.Equal("530801", CcTest.Hex(new ScheduleStateGet(), 2));
        Assert.Equal("530A01", CcTest.Hex(new ScheduleSupportedCommandsGet(), 4));
    }

    [Fact]
    public void Supported_report()
    {
        // 10 schedules, now + time + weekdays, fallback, enabling (bit 7 clear), 2 command classes, override with both types
        var report = CcTest.Parse<ScheduleSupportedReport>("53020A4B022501400083");
        Assert.Equal(10, report.ScheduleCount);
        Assert.Equal(ScheduleStartOptions.Now | ScheduleStartOptions.HourAndMinute | ScheduleStartOptions.Weekdays, report.StartOptions);
        Assert.True(report.SupportsFallback && report.SupportsEnabling && report.SupportsOverride);
        Assert.Equal(ScheduleOverrideTypes.Advance | ScheduleOverrideTypes.RunForever, report.OverrideTypes);
        Assert.Equal([new(CommandClasses.BinarySwitch, ScheduleCommandSupport.SetOnly), new(CommandClasses.ThermostatMode, ScheduleCommandSupport.All)], report.SchedulableCommandClasses!);
        Assert.Equal((1, 1), (report.Block, report.BlockCount));
        Assert.Equal("53020A4B022501400083", CcTest.Hex(report, 1));

        // 0xFF: everything, without a list; bit 7 set means that enabling is not supported
        var all = CcTest.Parse<ScheduleSupportedReport>("53020181FF000203", 2);
        Assert.Null(all.SchedulableCommandClasses);
        Assert.False(all.SupportsEnabling);
        Assert.Equal((2, 3), (all.Block, all.BlockCount));
        Assert.Equal("53020181FF000203", CcTest.Hex(all, 2));
    }

    [Fact]
    public void Set_writes_the_start_time_duration_and_commands()
    {
        var on = new BinarySwitchSet(true);
        // Mondays and Fridays at 6:30 for 2 hours
        Assert.Equal("530301" + "00" + "FF000011261E0002" + "0001" + "042501FFFF",
            CcTest.Hex(new ScheduleSet(1, Weekdays0630, ScheduleDuration.Hours(2), [on]), 1));
        // At once, until removed
        Assert.Equal("5303FF" + "01" + "FF0000007F3F0002" + "0001" + "042501FFFF",
            CcTest.Hex(new ScheduleSet(ScheduleCc.OverrideScheduleId, ScheduleStart.Now, ScheduleDuration.Forever, [on]), 2));
        // 24 December 2026, 18:00, 90 minutes, block 2, again every 3 days
        Assert.Equal("530302" + "02" + "1A3C38001200005A" + "0001" + "042501FFFF",
            CcTest.Hex(new ScheduleSet(2, new() { Year = 26, Month = 12, Day = 24, Hour = 18, Minute = 0 }, ScheduleDuration.Minutes(90), [on], 2,
                new(ScheduleRecurrenceUnit.Days, 3)), 3));
        // In 1 day, 2 hours and 5 minutes
        Assert.Equal("530301" + "01" + "FF00010002450001" + "0001" + "042501FFFF",
            CcTest.Hex(new ScheduleSet(1, ScheduleStart.After(new TimeSpan(1, 2, 5, 0)), ScheduleDuration.Minutes(1), [on]), 3));
        // The fallback schedule has no time
        Assert.Equal("5303FE" + "01" + "0000000000000000" + "0001" + "042501FFFF",
            CcTest.Hex(new ScheduleSet(ScheduleCc.FallbackScheduleId, Weekdays0630, ScheduleDuration.Hours(2), [on]), 2));
    }

    [Fact]
    public void Set_reads_back()
    {
        var set = CcTest.Parse<ScheduleSet>("5303020" + "21A3C38001200005A" + "0001" + "042501FFFF", 3);
        Assert.Equal(new ScheduleStart { Year = 26, Month = 12, Day = 24, Hour = 18, Minute = 0 }, set.Start);
        Assert.Equal(ScheduleDuration.Minutes(90), set.Duration);
        Assert.Equal(new ScheduleRecurrence(ScheduleRecurrenceUnit.Days, 3), set.Recurrence);
        Assert.Equal(2, set.Block);
        Assert.True(Assert.IsType<BinarySwitchSet>(set.Commands.Single()).TargetValue);
    }

    [Fact]
    public void Set_refuses_what_a_device_must_not_get()
    {
        static void Refused(byte id, ScheduleStart start, ScheduleDuration duration, byte interval = 0) =>
            Assert.Throws<ArgumentException>(() => new ScheduleSet(id, start, duration, [], recurrence: new(ScheduleRecurrenceUnit.Hours, interval)));

        Refused(0, ScheduleStart.Now, ScheduleDuration.Hours(1));
        Refused(1, ScheduleStart.Now, ScheduleDuration.Forever); // override schedule only
        Refused(1, new() { Hour = 24 }, ScheduleDuration.Hours(1));
        Refused(1, new() { Day = 1, Weekdays = ScheduleWeekdays.Monday }, ScheduleDuration.Hours(1));
        Refused(1, new() { Month = 1, IsRelative = true }, ScheduleDuration.Hours(1));
        Refused(1, ScheduleStart.Now, ScheduleDuration.Hours(1), 16);
        Assert.Throws<ArgumentOutOfRangeException>(() => ScheduleStart.After(TimeSpan.FromDays(32)));
    }

    [Fact]
    public void Report_has_the_state_or_the_interval()
    {
        var state = CcTest.Parse<ScheduleReport>("530501" + "01" + "FF300011261E0002" + "0001" + "042501FFFF", 3);
        Assert.Equal(ScheduleState.Active, state.State);
        Assert.Null(state.Recurrence);
        Assert.Equal(Weekdays0630, state.Start);
        Assert.Equal((int)ScheduleState.Active, CcTest.Values(state)[ScheduleCc.State(1)]);
        Assert.True(new ScheduleGet(1).IsExpectedReport(state));
        Assert.False(new ScheduleGet(1, 2).IsExpectedReport(state));
        Assert.Equal("530501" + "01" + "FF300011261E0002" + "0001" + "042501FFFF", CcTest.Hex(state, 3));

        var interval = CcTest.Parse<ScheduleReport>("530501" + "01" + "FF20C011261E0002" + "0000", 3);
        Assert.Null(interval.State);
        Assert.Equal(new ScheduleRecurrence(ScheduleRecurrenceUnit.Weeks, 2), interval.Recurrence);
        Assert.Empty(interval.GetValues());

        // An unused schedule: all zero. Byte 2 is reserved in version 1.
        var unused = CcTest.Parse<ScheduleReport>("530504" + "00" + "0000000000000000" + "0000");
        Assert.Equal(ScheduleState.NotUsed, unused.State);
        Assert.Equal(1, unused.Block);
        Assert.Empty(unused.Commands);
        Assert.Null(CcTest.Values(unused)[ScheduleCc.Enabled(4)]);

        var overriding = CcTest.Parse<ScheduleReport>("5305FF" + "01" + "FF3000007F3F0002" + "0000", 2);
        Assert.Equal([ScheduleCc.OverrideActive()], CcTest.Values(overriding).Keys);
    }

    [Fact]
    public void Split_reports_are_merged()
    {
        var a = CcTest.Parse<ScheduleReport>("530501" + "01" + "FF300011261E0002" + "0101" + "042501FFFF", 2);
        var b = CcTest.Parse<ScheduleReport>("530501" + "01" + "FF300011261E0002" + "0001" + "03400101", 2);
        Assert.Equal(1, a.ReportsToFollow);
        var merged = Assert.IsType<ScheduleReport>(((IPartialReport)b).Merge([a, b]));
        Assert.Equal([typeof(BinarySwitchSet), typeof(ThermostatModeSet)], merged.Commands.Select(c => c.GetType()));
        Assert.Equal(ScheduleState.Active, merged.State);
        Assert.Equal(2, merged.NodeId);

        // Five schedules in two reports, each with the block at the end; the last half byte is not a schedule.
        var c = CcTest.Parse<ScheduleStateReport>("530905" + "03" + "3240" + "01", 2);
        var d = CcTest.Parse<ScheduleStateReport>("530905" + "01" + "05" + "01", 2);
        var states = Assert.IsType<ScheduleStateReport>(((IPartialReport)d).Merge([c, d]));
        Assert.True(states.OverrideActive);
        Assert.Equal([ScheduleState.NotActive, ScheduleState.Active, ScheduleState.NotUsed, ScheduleState.Disabled, ScheduleState.Overridden], states.States);
    }

    [Fact]
    public void State_report()
    {
        var v1 = CcTest.Parse<ScheduleStateReport>("5309030023" + "04", 1);
        Assert.Equal([ScheduleState.Active, ScheduleState.NotActive, ScheduleState.Disabled], v1.States);
        Assert.Equal("5309030023" + "04", CcTest.Hex(v1, 1));

        // Old forms with "override", and a reserved one that leaves the value as it is
        var old = CcTest.Parse<ScheduleStateReport>("530904016" + "1" + "9702", 2);
        Assert.Equal([ScheduleState.NotUsed, ScheduleState.NotActive, ScheduleState.Disabled, null], old.States);
        Assert.Equal(2, old.Block);
        Assert.False(CcTest.Values(old).ContainsKey(ScheduleCc.State(4, 2)));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("53090400", 2).Reason);
    }

    [Fact]
    public void Supported_commands_with_an_extended_command_class()
    {
        var report = CcTest.Parse<ScheduleSupportedCommandsReport>("530B0102" + "250101" + "F1000201" + "02", 4);
        Assert.Equal([1], report.Commands[CommandClasses.BinarySwitch]);
        Assert.Equal([1, 2], report.Commands[(CommandClasses)0xF100]);
        Assert.Equal("530B0102" + "250101" + "F1000201" + "02", CcTest.Hex(report, 4));
    }

    [Fact]
    public async Task Interview_asks_every_block()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.Schedule, 2, c => c switch
        {
            ScheduleSupportedGet { Block: 1 } => "53020203FF000102",
            ScheduleSupportedGet { Block: 2 } => "53020183FF000202",
            ScheduleStateGet { Block: 1 } => "530902004301",
            ScheduleStateGet { Block: 2 } => "530901000202",
            _ => null,
        });
        Assert.True((await ScheduleCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(4, ctx.Sent.Count);
        Assert.Equal((int)ScheduleState.Disabled, ctx.Values[ScheduleCc.State(2)]);
        Assert.Equal(false, ctx.Values[ScheduleCc.Enabled(2)]);
        Assert.True(ctx.Metadata[ScheduleCc.Enabled(2)].Writeable);
        Assert.Equal(true, ctx.Values[ScheduleCc.Enabled(1, 2)]);
        Assert.False(ctx.Metadata[ScheduleCc.Enabled(1, 2)].Writeable); // block 2 cannot switch them on and off

        Assert.Equal("5307010002", CcTest.Hex(ScheduleCc.Definition.SetValue!(ScheduleCc.Enabled(1, 2), false, ValueSetOptions.None)!, 2));
        Assert.Equal(2, Assert.IsType<ScheduleStateGet>(ScheduleCc.Definition.PollValue!(ScheduleCc.State(1, 2))).Block);
    }

    [Fact]
    public async Task Interview_of_version_1_has_one_block()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.Schedule, 1, c => c is ScheduleSupportedGet ? "53020103FF00" : "5309010002");
        Assert.True((await ScheduleCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(["5301", "5308"], ctx.Sent.Select(c => CcTest.Hex(c, 1)));
        Assert.Equal((int)ScheduleState.NotActive, ctx.Values[ScheduleCc.State(1)]);
    }
}
