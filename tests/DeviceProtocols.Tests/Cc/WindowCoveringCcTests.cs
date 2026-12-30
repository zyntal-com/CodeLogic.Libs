using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class WindowCoveringCcTests
{
    [Fact]
    public void Supported_get_and_report()
    {
        var get = new WindowCoveringSupportedGet();
        Assert.Equal("6A01", CcTest.Hex(get));
        // Parameters 1 (Outbound Left), 11 (Vertical Slats Angle), 13 (Outbound Bottom)
        var report = CcTest.Parse<WindowCoveringSupportedReport>("6A02020228");
        Assert.Equal([1, 11, 13], report.SupportedParameters);
        Assert.True(get.IsExpectedReport(report));
        Assert.Equal("6A02020228", CcTest.Hex(report));
        Assert.Equal(report.SupportedParameters, CcTest.Values(report)[WindowCoveringCc.SupportedParameters()]);
    }

    [Fact]
    public void Supported_report_ignores_the_reserved_bits_of_the_length()
    {
        var report = CcTest.Parse<WindowCoveringSupportedReport>("6A02F102");
        Assert.Equal([1], report.SupportedParameters);
        CcTest.Parse<UnknownCommand>("6A020202");
    }

    [Fact]
    public void Get_matches_only_its_parameter()
    {
        var get = new WindowCoveringGet(13);
        Assert.Equal("6A030D", CcTest.Hex(get));
        Assert.True(get.IsExpectedReport(CcTest.Parse<WindowCoveringReport>("6A040D0A3205")));
        Assert.False(get.IsExpectedReport(CcTest.Parse<WindowCoveringReport>("6A040B0A3205")));
        Assert.Equal(13, CcTest.Parse<WindowCoveringGet>("6A030D").Parameter);
    }

    [Fact]
    public void Report_values_and_metadata()
    {
        var report = CcTest.Parse<WindowCoveringReport>("6A040D0A3205");
        Assert.Equal(13, report.Parameter);
        Assert.Equal(10, report.CurrentValue);
        Assert.Equal(50, report.TargetValue);
        Assert.Equal(TimeSpan.FromSeconds(5), report.Duration.Value);
        Assert.Equal("6A040D0A3205", CcTest.Hex(report));

        var values = report.GetValues().ToDictionary(v => v.Id);
        Assert.Equal(10, values[WindowCoveringCc.CurrentValue(13)].Value);
        Assert.Equal(50, values[WindowCoveringCc.TargetValue(13)].Value);
        Assert.Equal("13", WindowCoveringCc.TargetValue(13).PropertyKey);
        Assert.Equal("Target value - Outbound Bottom", values[WindowCoveringCc.TargetValue(13)].Metadata!.Label);
        Assert.True(values[WindowCoveringCc.TargetValue(13)].Metadata!.Writeable);
        Assert.Equal("Remaining duration - Outbound Bottom", values[WindowCoveringCc.DurationValue(13)].Metadata!.Label);
    }

    [Fact]
    public void Report_rejects_levels_above_99_and_unknown_parameters()
    {
        CcTest.Parse<UnknownCommand>("6A040D643205");
        CcTest.Parse<UnknownCommand>("6A04180A3205");
        CcTest.Parse<UnknownCommand>("6A040D0A32");
    }

    [Fact]
    public void Metadata_for_slats_and_no_position_parameters()
    {
        Assert.False(WindowCoveringCc.TargetValueMetadata(10).Writeable);
        Assert.Equal("Closed (right inside)", WindowCoveringCc.MetadataStates(11)[0]);
        Assert.Equal("Closed (down inside)", WindowCoveringCc.MetadataStates(23)[99]);
        Assert.Equal("Open", WindowCoveringCc.MetadataStates(1)[99]);
        Assert.Equal("Change tilt (left inside) - Vertical Slats Angle", WindowCoveringCc.LevelChangeMetadata(11, LevelChangeDirection.Up).Label);
        Assert.Equal("Change tilt (up inside) - Horizontal Slats Angle", WindowCoveringCc.LevelChangeMetadata(23, LevelChangeDirection.Down).Label);
        Assert.Equal("Close - Outbound Left", WindowCoveringCc.LevelChangeMetadata(1, LevelChangeDirection.Down).Label);
    }

    [Fact]
    public void Set_with_several_targets_and_duration()
    {
        var set = new WindowCoveringSet([new(1, 50), new(13, 99)], Duration.FromTime(TimeSpan.FromSeconds(10)));
        Assert.Equal("6A050201320D630A", CcTest.Hex(set));
        Assert.Equal("6A05010132FF", CcTest.Hex(new WindowCoveringSet([new(1, 50)])));
        var parsed = CcTest.Parse<WindowCoveringSet>("6A050201320D630A");
        Assert.Equal(2, parsed.TargetValues.Count);
        Assert.Equal(new WindowCoveringTarget(13, 99), parsed.TargetValues[1]);
        Assert.Equal(TimeSpan.FromSeconds(10), parsed.Duration!.Value.Value);
        Assert.Null(CcTest.Parse<WindowCoveringSet>("6A05010132").Duration);
    }

    [Fact]
    public void Start_and_stop_level_change()
    {
        Assert.Equal("6A06400DFF", CcTest.Hex(new WindowCoveringStartLevelChange(13, LevelChangeDirection.Down)));
        Assert.Equal("6A06000D05", CcTest.Hex(new WindowCoveringStartLevelChange(13, LevelChangeDirection.Up, Duration.FromTime(TimeSpan.FromSeconds(5)))));
        var start = CcTest.Parse<WindowCoveringStartLevelChange>("6A06400D");
        Assert.Equal(LevelChangeDirection.Down, start.Direction);
        Assert.Equal(13, start.Parameter);
        Assert.Null(start.Duration);
        Assert.Equal("6A070D", CcTest.Hex(new WindowCoveringStopLevelChange(13)));
        Assert.Equal(13, CcTest.Parse<WindowCoveringStopLevelChange>("6A070D").Parameter);
    }

    [Fact]
    public void Set_value_poll_and_current_value_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.WindowCovering)!;
        var options = new ValueSetOptions { TransitionDuration = Duration.FromTime(TimeSpan.FromSeconds(3)) };
        var set = Assert.IsType<WindowCoveringSet>(def.SetValue!(WindowCoveringCc.TargetValue(13), 40, options));
        Assert.Equal(new WindowCoveringTarget(13, 40), set.TargetValues.Single());
        Assert.Equal(TimeSpan.FromSeconds(3), set.Duration!.Value.Value);
        Assert.Throws<ArgumentException>(() => def.SetValue(WindowCoveringCc.TargetValue(12), 40, options));
        Assert.Throws<ArgumentException>(() => def.SetValue(WindowCoveringCc.TargetValue(13), true, options));

        var up = Assert.IsType<WindowCoveringStartLevelChange>(def.SetValue(WindowCoveringCc.LevelChangeUp(12), true, options));
        Assert.Equal(LevelChangeDirection.Up, up.Direction);
        Assert.Equal(12, up.Parameter);
        Assert.IsType<WindowCoveringStopLevelChange>(def.SetValue(WindowCoveringCc.LevelChangeDown(12), false, options));
        Assert.Null(def.SetValue(WindowCoveringCc.CurrentValue(13), 1, options));

        Assert.Equal(13, Assert.IsType<WindowCoveringGet>(def.PollValue!(WindowCoveringCc.DurationValue(13))).Parameter);
        Assert.Throws<ArgumentException>(() => def.PollValue(new ValueId(CommandClasses.WindowCovering, 0, "currentValue")));
        Assert.Null(def.PollValue(WindowCoveringCc.LevelChangeUp(1)));
        Assert.Equal(WindowCoveringCc.CurrentValue(13, 2), def.CurrentValueFor!(WindowCoveringCc.TargetValue(13, 2)));
    }

    [Fact]
    public void Values_out_of_range_are_refused_and_only_positions_allow_manual_entry()
    {
        var def = CcRegistry.Get(CommandClasses.WindowCovering)!;
        Assert.Throws<ArgumentException>(() => def.SetValue!(WindowCoveringCc.TargetValue(13), 256, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue!(WindowCoveringCc.TargetValue(13), -1, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue!(WindowCoveringCc.LevelChangeUp(24), true, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.PollValue!(WindowCoveringCc.CurrentValue(24)));
        Assert.True(WindowCoveringCc.TargetValueMetadata(13).AllowManualEntry);
        Assert.False(WindowCoveringCc.TargetValueMetadata(12).AllowManualEntry);
    }
}
