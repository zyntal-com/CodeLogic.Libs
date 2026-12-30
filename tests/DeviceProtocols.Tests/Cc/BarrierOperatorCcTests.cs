using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class BarrierOperatorCcTests
{
    [Fact]
    public void Set_only_open_or_closed()
    {
        Assert.Equal("6601FF", CcTest.Hex(new BarrierOperatorSet(BarrierState.Open)));
        Assert.Equal("660100", CcTest.Hex(new BarrierOperatorSet(BarrierState.Closed)));
        Assert.Throws<ArgumentException>(() => new BarrierOperatorSet(BarrierState.Stopped));
        Assert.Equal(BarrierState.Open, CcTest.Parse<BarrierOperatorSet>("6601FF").TargetState);
        CcTest.Parse<UnknownCommand>("660150");
    }

    [Theory]
    [InlineData("00", 0, BarrierState.Closed)]
    [InlineData("32", 50, BarrierState.Stopped)]
    [InlineData("FF", 100, BarrierState.Open)]
    [InlineData("FC", null, BarrierState.Closing)]
    [InlineData("FD", null, BarrierState.Stopped)]
    [InlineData("FE", null, BarrierState.Opening)]
    [InlineData("70", null, null)]
    public void Report_position_and_state(string payload, int? position, BarrierState? state)
    {
        var report = CcTest.Parse<BarrierOperatorReport>("6603" + payload);
        Assert.Equal(position, report.Position);
        Assert.Equal(state, report.CurrentState);
        var values = CcTest.Values(report);
        Assert.Equal(position, values[BarrierOperatorCc.Position()]);
        Assert.Equal(state is { } s ? (int)s : null, values[BarrierOperatorCc.CurrentState()]);
    }

    [Fact]
    public void Report_serializes_position_when_stopped()
    {
        Assert.Equal("660332", CcTest.Hex(new BarrierOperatorReport(50, BarrierState.Stopped)));
        Assert.Equal("6603FC", CcTest.Hex(new BarrierOperatorReport(null, BarrierState.Closing)));
        Assert.Throws<InvalidOperationException>(() => CcTest.Hex(new BarrierOperatorReport(10, null)));
    }

    [Fact]
    public void Get_expects_the_report()
    {
        var get = new BarrierOperatorGet();
        Assert.Equal("6602", CcTest.Hex(get));
        Assert.True(get.IsExpectedReport(CcTest.Parse<BarrierOperatorReport>("660300")));
    }

    [Fact]
    public void Signaling_capabilities()
    {
        var get = new BarrierOperatorSignalingCapabilitiesGet();
        Assert.Equal("6604", CcTest.Hex(get));
        var report = CcTest.Parse<BarrierOperatorSignalingCapabilitiesReport>("660503");
        Assert.Equal([SubsystemType.Audible, SubsystemType.Visual], report.SupportedSubsystemTypes);
        Assert.True(get.IsExpectedReport(report));
        Assert.Equal("660503", CcTest.Hex(report));
        Assert.Equal(new[] { 1, 2 }, CcTest.Values(report)[BarrierOperatorCc.SupportedSubsystemTypes()]);
    }

    [Fact]
    public void Event_signaling_set_get_report()
    {
        Assert.Equal("660602FF", CcTest.Hex(new BarrierOperatorEventSignalingSet(SubsystemType.Visual, SubsystemState.On)));
        var set = CcTest.Parse<BarrierOperatorEventSignalingSet>("66060100");
        Assert.Equal(SubsystemType.Audible, set.SubsystemType);
        Assert.Equal(SubsystemState.Off, set.SubsystemState);
        CcTest.Parse<UnknownCommand>("66060300");

        var get = new BarrierOperatorEventSignalingGet(SubsystemType.Audible);
        Assert.Equal("660701", CcTest.Hex(get));
        Assert.Equal(SubsystemType.Audible, CcTest.Parse<BarrierOperatorEventSignalingGet>("660701").SubsystemType);

        var report = CcTest.Parse<BarrierOperatorEventSignalingReport>("660801FF");
        Assert.True(get.IsExpectedReport(report));
        var value = Assert.Single(report.GetValues());
        Assert.Equal(BarrierOperatorCc.SignalingState(SubsystemType.Audible), value.Id);
        Assert.Equal("1", value.Id.PropertyKey);
        Assert.Equal(0xFF, value.Value);
        Assert.Equal("Signaling State (Audible)", value.Metadata!.Label);
        CcTest.Parse<UnknownCommand>("66080150");
    }

    [Fact]
    public void Set_value_poll_and_current_value_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.BarrierOperator)!;
        Assert.Equal(BarrierState.Closed, Assert.IsType<BarrierOperatorSet>(def.SetValue!(BarrierOperatorCc.TargetState(), 0, ValueSetOptions.None)).TargetState);
        Assert.Equal(BarrierState.Open, Assert.IsType<BarrierOperatorSet>(def.SetValue(BarrierOperatorCc.TargetState(), 99, ValueSetOptions.None)).TargetState);
        var sig = Assert.IsType<BarrierOperatorEventSignalingSet>(def.SetValue(BarrierOperatorCc.SignalingState(SubsystemType.Visual), 0, ValueSetOptions.None));
        Assert.Equal(SubsystemType.Visual, sig.SubsystemType);
        Assert.Equal(SubsystemState.Off, sig.SubsystemState);
        Assert.Throws<ArgumentException>(() => def.SetValue(new ValueId(CommandClasses.BarrierOperator, 0, "signalingState"), 0, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(BarrierOperatorCc.TargetState(), true, ValueSetOptions.None));
        Assert.Null(def.SetValue(BarrierOperatorCc.Position(), 1, ValueSetOptions.None));

        Assert.IsType<BarrierOperatorGet>(def.PollValue!(BarrierOperatorCc.Position()));
        Assert.IsType<BarrierOperatorGet>(def.PollValue(BarrierOperatorCc.CurrentState()));
        Assert.Equal(SubsystemType.Visual, Assert.IsType<BarrierOperatorEventSignalingGet>(def.PollValue(BarrierOperatorCc.SignalingState(SubsystemType.Visual))).SubsystemType);
        Assert.Null(def.PollValue(BarrierOperatorCc.TargetState()));
        Assert.Equal(BarrierOperatorCc.CurrentState(1), def.CurrentValueFor!(BarrierOperatorCc.TargetState(1)));
    }

    [Fact]
    public void Signaling_state_only_takes_known_values()
    {
        var def = CcRegistry.Get(CommandClasses.BarrierOperator)!;
        Assert.Throws<ArgumentException>(() => def.SetValue!(BarrierOperatorCc.SignalingState(SubsystemType.Visual), 256, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue!(BarrierOperatorCc.SignalingState(SubsystemType.Visual), 1, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue!(BarrierOperatorCc.SignalingState((SubsystemType)3), 0, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.PollValue!(BarrierOperatorCc.SignalingState((SubsystemType)3)));
    }

    [Fact]
    public async Task Refresh_queries_the_subsystems_restored_from_the_cache()
    {
        var ctx = new SpecializedGroup1InterviewContext(CommandClasses.BarrierOperator, 1, _ => null);
        ctx.Values[BarrierOperatorCc.SupportedSubsystemTypes()] = new[] { 1, 2, 5 }; // lists come back from the network cache as int[]
        await CcRegistry.Get(CommandClasses.BarrierOperator)!.Interviewer!.RefreshValuesAsync(ctx, CancellationToken.None);
        Assert.Equal([SubsystemType.Audible, SubsystemType.Visual], ctx.Sent.OfType<BarrierOperatorEventSignalingGet>().Select(g => g.SubsystemType));
        Assert.IsType<BarrierOperatorGet>(ctx.Sent.Last());
    }
}
