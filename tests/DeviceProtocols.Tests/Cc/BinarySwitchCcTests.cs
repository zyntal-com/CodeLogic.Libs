using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

namespace DeviceProtocols.Tests.Cc;

public class BinarySwitchCcTests
{
    [Fact]
    public void Set_always_sends_the_duration()
    {
        var set = new BinarySwitchSet(true, Duration.FromTime(TimeSpan.FromSeconds(5)));
        Assert.Equal("2501FF05", CcTest.Hex(set, version: 1));
        Assert.Equal("2501FF05", CcTest.Hex(set, version: 2));
        Assert.Equal("250100FF", CcTest.Hex(new BinarySwitchSet(false))); // zwave-js: the default duration is 0xFF
    }

    [Fact]
    public void Get_expects_the_report()
    {
        var get = new BinarySwitchGet();
        Assert.Equal("2502", CcTest.Hex(get));
        Assert.True(get.IsExpectedReport(CcTest.Parse<BinarySwitchReport>("2503FF")));
    }

    [Fact]
    public void Report_v1_and_v2()
    {
        var v1 = CcTest.Parse<BinarySwitchReport>("2503FF");
        Assert.True(v1.CurrentValue);
        Assert.Null(v1.TargetValue);
        Assert.Single(v1.GetValues());

        var v2 = CcTest.Parse<BinarySwitchReport>("250300FF81");
        Assert.False(v2.CurrentValue);
        Assert.True(v2.TargetValue);
        Assert.Equal(TimeSpan.FromMinutes(2), v2.Duration!.Value.Value);
        Assert.Equal(true, CcTest.Values(v2)[BinarySwitchCc.TargetValue()]);

        Assert.Null(CcTest.Parse<BinarySwitchReport>("2503FE").CurrentValue);
    }

    [Fact]
    public void Truncated_report_is_unknown_with_a_reason()
    {
        var u = CcTest.Parse<UnknownCommand>("2503");
        Assert.NotNull(u.Reason);
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CL.DeviceProtocols.Protocols.ZWave.Core.CommandClasses.BinarySwitch)!;
        var set = Assert.IsType<BinarySwitchSet>(def.SetValue!(BinarySwitchCc.TargetValue(1), true, ValueSetOptions.None));
        Assert.True(set.TargetValue);
        Assert.Null(def.SetValue(BinarySwitchCc.CurrentValue(), true, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(BinarySwitchCc.TargetValue(), 5, ValueSetOptions.None));
        Assert.IsType<BinarySwitchGet>(def.PollValue!(BinarySwitchCc.CurrentValue()));
    }

    [Theory]
    [InlineData(0, (byte)0x00)]
    [InlineData(127, (byte)0x7F)]
    [InlineData(180, (byte)0x82)]
    [InlineData(60 * 126, (byte)0xFD)]
    [InlineData(60 * 200, (byte)0xFE)]
    public void Duration_encoding(int seconds, byte expected) =>
        Assert.Equal(expected, Duration.FromTime(TimeSpan.FromSeconds(seconds)).Encode());

    [Fact]
    public void Report_with_an_unknown_target_keeps_the_duration()
    {
        var report = CcTest.Parse<BinarySwitchReport>("2503FFFE05");
        Assert.True(report.HasTarget);
        Assert.Null(report.TargetValue);
        var values = CcTest.Values(report);
        Assert.Null(values[BinarySwitchCc.TargetValue()]);
        Assert.Equal(Duration.FromTime(TimeSpan.FromSeconds(5)), values[BinarySwitchCc.DurationValue()]);
        Assert.Equal("2503FFFE05", CcTest.Hex(report));
        Assert.Equal("2503FF0000", CcTest.Hex(new BinarySwitchReport(true, false))); // no duration: 0
    }

    [Fact]
    public void Reserved_values_do_not_replace_the_stored_state()
    {
        Assert.Empty(CcTest.Parse<BinarySwitchReport>("250342").GetValues());
        Assert.Equal([BinarySwitchCc.CurrentValue(), BinarySwitchCc.DurationValue()],
            CcTest.Parse<BinarySwitchReport>("2503FF4200").GetValues().Select(v => v.Id));
        Assert.Null(Assert.Single(CcTest.Parse<BinarySwitchReport>("2503FE").GetValues()).Value); // 0xFE is "unknown"
    }

    [Fact]
    public void Interview_makes_the_target_of_a_version_1_switch_known()
    {
        var ctx = new Group1InterviewContext(CL.DeviceProtocols.Protocols.ZWave.Core.CommandClasses.BinarySwitch, 1, _ => CcTest.Parse<BinarySwitchReport>("2503FF"));
        Assert.True(ctx.Interview().IsSuccess);
        Assert.Equal(true, ctx.Values[BinarySwitchCc.CurrentValue()]);
        Assert.True(ctx.Metadata[BinarySwitchCc.TargetValue()].Writeable);
        Assert.False(ctx.Values.ContainsKey(BinarySwitchCc.TargetValue()));
    }
}
