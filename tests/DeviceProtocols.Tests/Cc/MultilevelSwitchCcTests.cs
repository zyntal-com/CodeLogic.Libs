using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class MultilevelSwitchCcTests
{
    private static CcDefinition Def => CcRegistry.Get(CommandClasses.MultilevelSwitch)!;

    [Fact]
    public void Get_and_SupportedGet_serialize()
    {
        Assert.Equal("2602", CcTest.Hex(new MultilevelSwitchGet()));
        Assert.Equal("2606", CcTest.Hex(new MultilevelSwitchSupportedGet()));
        Assert.Equal("2605", CcTest.Hex(new MultilevelSwitchStopLevelChange()));
    }

    [Fact]
    public void Set_always_sends_the_duration()
    {
        // zwave-js vectors: default duration 0xFF even for v1, 2 minutes = 0x81.
        Assert.Equal("260137FF", CcTest.Hex(new MultilevelSwitchSet(55), version: 1));
        Assert.Equal("26013782", CcTest.Hex(new MultilevelSwitchSet(55, Duration.FromTime(TimeSpan.FromMinutes(3))), version: 2));
        var parsed = CcTest.Parse<MultilevelSwitchSet>("26013781"); // zwave-js vector: 2 minutes
        Assert.Equal(55, parsed.TargetValue);
        Assert.Equal(TimeSpan.FromMinutes(2), parsed.Duration!.Value.Value);
    }

    [Fact]
    public void Report_v1_and_v4()
    {
        var v1 = CcTest.Parse<MultilevelSwitchReport>("260337");
        Assert.Equal(55, v1.CurrentValue);
        Assert.False(v1.HasTarget);
        Assert.Single(v1.GetValues());

        var v4 = CcTest.Parse<MultilevelSwitchReport>("2603374201");
        Assert.Equal(55, v4.CurrentValue);
        Assert.Equal(66, v4.TargetValue);
        Assert.Equal(TimeSpan.FromSeconds(1), v4.Duration!.Value.Value);
        var values = CcTest.Values(v4);
        Assert.Equal(55, values[MultilevelSwitchCc.CurrentValue()]);
        Assert.Equal(66, values[MultilevelSwitchCc.TargetValue()]);
        Assert.True(values.ContainsKey(MultilevelSwitchCc.DurationValue()));

        Assert.Equal(99, CcTest.Parse<MultilevelSwitchReport>("2603FF").CurrentValue);
        Assert.Null(CcTest.Parse<MultilevelSwitchReport>("2603FE").CurrentValue);
        Assert.Equal("2603374201", CcTest.Hex(new MultilevelSwitchReport(55, 66, Duration.FromTime(TimeSpan.FromSeconds(1)), true)));
    }

    [Fact]
    public void StartLevelChange_serializes_and_parses()
    {
        // zwave-js vector: down, ignore start level, start 50, 3 seconds.
        var cc = new MultilevelSwitchStartLevelChange(LevelChangeDirection.Down, true, 50, Duration.FromTime(TimeSpan.FromSeconds(3)));
        Assert.Equal("2604603203", CcTest.Hex(cc, version: 2));
        var parsed = CcTest.Parse<MultilevelSwitchStartLevelChange>("2604603203");
        Assert.Equal(LevelChangeDirection.Down, parsed.Direction);
        Assert.True(parsed.IgnoreStartLevel);
        Assert.Equal(50, parsed.StartLevel);
        Assert.Equal("26040000FF", CcTest.Hex(new MultilevelSwitchStartLevelChange(LevelChangeDirection.Up, false)));
    }

    [Fact]
    public void SupportedReport_stores_the_switch_type()
    {
        var report = CcTest.Parse<MultilevelSwitchSupportedReport>("2607E3");
        Assert.Equal(MultilevelSwitchType.CloseOpen, report.SwitchType);
        Assert.Equal(3, CcTest.Values(report)[MultilevelSwitchCc.SwitchTypeValue()]);
        Assert.Equal("260703", CcTest.Hex(report));
        Assert.True(new MultilevelSwitchSupportedGet().IsExpectedReport(report));
    }

    [Fact]
    public void Unknown_command_and_truncated_payloads()
    {
        Assert.Null(CcTest.Parse<UnknownCommand>("26FF").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("2603").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("260460").Reason);
    }

    [Fact]
    public void Set_value_hooks()
    {
        var options = new ValueSetOptions { TransitionDuration = Duration.FromTime(TimeSpan.FromSeconds(5)) };
        var set = Assert.IsType<MultilevelSwitchSet>(Def.SetValue!(MultilevelSwitchCc.TargetValue(), 40, options));
        Assert.Equal(40, set.TargetValue);
        Assert.Equal(TimeSpan.FromSeconds(5), set.Duration!.Value.Value);
        Assert.Equal(255, Assert.IsType<MultilevelSwitchSet>(Def.SetValue(MultilevelSwitchCc.RestorePrevious(), true, ValueSetOptions.None)).TargetValue);

        var up = Assert.IsType<MultilevelSwitchStartLevelChange>(Def.SetValue(new ValueId(CommandClasses.MultilevelSwitch, 0, "Open"), true, ValueSetOptions.None));
        Assert.Equal(LevelChangeDirection.Up, up.Direction);
        Assert.True(up.IgnoreStartLevel);
        var down = Assert.IsType<MultilevelSwitchStartLevelChange>(Def.SetValue(MultilevelSwitchCc.LevelChangeDown(MultilevelSwitchType.DownUp), true, ValueSetOptions.None));
        Assert.Equal(LevelChangeDirection.Down, down.Direction);
        Assert.IsType<MultilevelSwitchStopLevelChange>(Def.SetValue(MultilevelSwitchCc.LevelChangeUp(MultilevelSwitchType.DownUp), false, ValueSetOptions.None));

        Assert.Null(Def.SetValue(MultilevelSwitchCc.CurrentValue(), 1, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => Def.SetValue(MultilevelSwitchCc.TargetValue(), "x", ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => Def.SetValue(MultilevelSwitchCc.LevelChangeUp(MultilevelSwitchType.DownUp), 1, ValueSetOptions.None));
    }

    [Fact]
    public void Poll_current_value_and_basic_mapping()
    {
        Assert.IsType<MultilevelSwitchGet>(Def.PollValue!(MultilevelSwitchCc.DurationValue()));
        Assert.Null(Def.PollValue(MultilevelSwitchCc.RestorePrevious()));
        Assert.Equal(MultilevelSwitchCc.CurrentValue(2), Def.CurrentValueFor!(MultilevelSwitchCc.TargetValue(2)));
        Assert.Null(Def.CurrentValueFor(MultilevelSwitchCc.CurrentValue()));
        var mapped = Assert.Single(Def.MapBasicValue!(1, 42));
        Assert.Equal(MultilevelSwitchCc.CurrentValue(1), mapped.Id);
        Assert.Equal(42, mapped.Value);
    }

    [Fact]
    public void Interview_v3_creates_level_change_metadata_for_the_switch_type()
    {
        var ctx = new Group1InterviewContext(CommandClasses.MultilevelSwitch, 4, cmd => cmd switch
        {
            MultilevelSwitchSupportedGet => CcTest.Parse<MultilevelSwitchSupportedReport>("260703"),
            MultilevelSwitchGet => CcTest.Parse<MultilevelSwitchReport>("260332"),
            _ => null,
        });
        Assert.True(ctx.Interview().IsSuccess);
        Assert.Equal("Perform a level change (Open)", ctx.Metadata[MultilevelSwitchCc.LevelChangeUp(MultilevelSwitchType.CloseOpen)].Label);
        Assert.True(ctx.Metadata.ContainsKey(new ValueId(CommandClasses.MultilevelSwitch, 0, "Close")));
        Assert.Equal(50, ctx.Values[MultilevelSwitchCc.CurrentValue()]);

        var v1 = new Group1InterviewContext(CommandClasses.MultilevelSwitch, 1, _ => CcTest.Parse<MultilevelSwitchReport>("260300"));
        Assert.True(v1.Interview().IsSuccess);
        Assert.True(v1.Metadata.ContainsKey(new ValueId(CommandClasses.MultilevelSwitch, 0, "Up")));
        Assert.DoesNotContain(v1.Sent, c => c is MultilevelSwitchSupportedGet);
    }

    [Fact]
    public void Reserved_values_do_not_replace_the_stored_level()
    {
        Assert.Empty(CcTest.Parse<MultilevelSwitchReport>("260364").GetValues()); // 100
        Assert.Equal([MultilevelSwitchCc.CurrentValue(), MultilevelSwitchCc.DurationValue()],
            CcTest.Parse<MultilevelSwitchReport>("2603006400").GetValues().Select(v => v.Id));
        var unknownTarget = CcTest.Values(CcTest.Parse<MultilevelSwitchReport>("260300FE00"));
        Assert.Null(unknownTarget[MultilevelSwitchCc.TargetValue()]);
    }

    [Fact]
    public void Default_duration_of_a_received_set_stays_the_default()
    {
        var set = CcTest.Parse<MultilevelSwitchSet>("260137FF");
        Assert.Null(set.Duration);
        Assert.Equal("260137FF", CcTest.Hex(set));
        var received = Assert.Single(set.GetValues());
        Assert.Equal(MultilevelSwitchCc.EventValue(), received.Id);
        Assert.Equal(55, received.Value);
        Assert.True(received.IsEvent);
    }

    [Fact]
    public void Levels_outside_a_byte_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => Def.SetValue!(MultilevelSwitchCc.TargetValue(), 300, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => Def.SetValue!(MultilevelSwitchCc.TargetValue(), -1, ValueSetOptions.None));
    }

    [Fact]
    public void Reports_of_a_window_covering_are_stored_there()
    {
        var report = CcTest.Parse<MultilevelSwitchReport>("2603374201");
        var stored = new Dictionary<ValueId, object?>();
        Assert.Contains(report.GetValues(id => stored.GetValueOrDefault(id)), v => v.Id == MultilevelSwitchCc.CurrentValue());

        // Parameter 13 has a position (odd), 12 does not.
        stored[CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.WindowCoveringCc.SupportedParameters()] = new[] { 12, 13 };
        var values = report.GetValues(id => stored.GetValueOrDefault(id)).ToDictionary(v => v.Id, v => v.Value);
        Assert.Equal(3, values.Count);
        Assert.Equal(55, values[CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.WindowCoveringCc.CurrentValue(13)]);
        Assert.Equal(66, values[CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.WindowCoveringCc.TargetValue(13)]);
        Assert.Equal(Duration.FromTime(TimeSpan.FromSeconds(1)), values[CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.WindowCoveringCc.DurationValue(13)]);

        stored[CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.WindowCoveringCc.SupportedParameters()] = new[] { 12 };
        Assert.Contains(report.GetValues(id => stored.GetValueOrDefault(id)), v => v.Id == CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.WindowCoveringCc.CurrentValue(12));
    }

    [Fact]
    public void Interview_makes_the_writeable_values_known()
    {
        var ctx = new Group1InterviewContext(CommandClasses.MultilevelSwitch, 1, _ => CcTest.Parse<MultilevelSwitchReport>("260300"));
        Assert.True(ctx.Interview().IsSuccess);
        Assert.Equal(99, ctx.Metadata[MultilevelSwitchCc.TargetValue()].Max);
        var restore = ctx.Metadata[MultilevelSwitchCc.RestorePrevious()];
        Assert.False(restore.Readable);
        Assert.Equal("Restore", restore.States![1]);
    }
}
