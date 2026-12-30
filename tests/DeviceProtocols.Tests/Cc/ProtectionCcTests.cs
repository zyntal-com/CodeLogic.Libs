using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Spec-derived vectors (zwave-js has no byte-level Protection CC tests).
public class ProtectionCcTests
{
    [Fact]
    public void Set_always_sends_local_and_rf()
    {
        Assert.Equal("75010102", CcTest.Hex(new ProtectionSet(LocalProtectionState.ProtectedBySequence, RfProtectionState.NoResponse)));
        Assert.Equal("75010200", CcTest.Hex(new ProtectionSet(LocalProtectionState.NoOperationPossible)));
        var parsed = CcTest.Parse<ProtectionSet>("7501F2F1");
        Assert.Equal(LocalProtectionState.NoOperationPossible, parsed.Local);
        Assert.Equal(RfProtectionState.NoControl, parsed.Rf);
        Assert.Null(CcTest.Parse<ProtectionSet>("750101").Rf);
    }

    [Fact]
    public void Get_and_report_v1_v2()
    {
        var get = new ProtectionGet();
        Assert.Equal("7502", CcTest.Hex(get));

        var v1 = CcTest.Parse<ProtectionReport>("750302");
        Assert.True(get.IsExpectedReport(v1));
        Assert.Equal(LocalProtectionState.NoOperationPossible, v1.Local);
        Assert.Null(v1.Rf);
        Assert.Equal(2, Assert.Single(CcTest.Values(v1)).Value);
        Assert.Equal("750302", CcTest.Hex(v1));

        var v2 = CcTest.Parse<ProtectionReport>("75030001");
        var values = CcTest.Values(v2);
        Assert.Equal(0, values[ProtectionCc.LocalProtectionStateValue()]);
        Assert.Equal(1, values[ProtectionCc.RfProtectionStateValue()]);
        var meta = v2.GetValues().Single(v => v.Id.Property == "rf").Metadata!;
        Assert.Equal("RF protection state", meta.Label);
        Assert.Equal("NoControl", meta.States![1]);
        Assert.Equal("75030001", CcTest.Hex(v2));

        Assert.NotNull(CcTest.Parse<UnknownCommand>("7503").Reason);
    }

    [Fact]
    public void Supported_report()
    {
        Assert.Equal("7504", CcTest.Hex(new ProtectionSupportedGet()));
        var r = CcTest.Parse<ProtectionSupportedReport>("750503070003" + "00");
        Assert.True(r.SupportsTimeout);
        Assert.True(r.SupportsExclusiveControl);
        Assert.Equal([LocalProtectionState.Unprotected, LocalProtectionState.ProtectedBySequence, LocalProtectionState.NoOperationPossible], r.SupportedLocalStates);
        Assert.Equal([RfProtectionState.Unprotected, RfProtectionState.NoControl], r.SupportedRfStates);
        Assert.Equal("75050307000300", CcTest.Hex(r));
        var values = CcTest.Values(r);
        Assert.Equal(true, values[ProtectionCc.SupportsTimeoutValue()]);
        Assert.Equal(new[] { 0, 1 }, (int[])values[ProtectionCc.SupportedRfStatesValue()]!);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("7505030700").Reason);
    }

    [Fact]
    public void Exclusive_control()
    {
        Assert.Equal("750605", CcTest.Hex(new ProtectionExclusiveControlSet(5)));
        Assert.Equal(7, CcTest.Parse<ProtectionExclusiveControlSet>("750607").ExclusiveControlNodeId);
        var get = new ProtectionExclusiveControlGet();
        Assert.Equal("7507", CcTest.Hex(get));
        var report = CcTest.Parse<ProtectionExclusiveControlReport>("750805");
        Assert.True(get.IsExpectedReport(report));
        Assert.Equal(5, CcTest.Values(report)[ProtectionCc.ExclusiveControlNodeIdValue()]);
    }

    [Theory]
    [InlineData("00", ProtectionTimeoutUnit.None, 0)]
    [InlineData("1E", ProtectionTimeoutUnit.Seconds, 30)]
    [InlineData("41", ProtectionTimeoutUnit.Minutes, 2)]
    [InlineData("7F", ProtectionTimeoutUnit.Minutes, 64)]
    [InlineData("3C", ProtectionTimeoutUnit.Seconds, 60)]
    [InlineData("C1", ProtectionTimeoutUnit.Minutes, 130)]
    [InlineData("FE", ProtectionTimeoutUnit.Minutes, 191)]
    [InlineData("FF", ProtectionTimeoutUnit.Infinite, 0)]
    public void Timeout_report(string hex, ProtectionTimeoutUnit unit, int value)
    {
        var report = CcTest.Parse<ProtectionTimeoutReport>("750B" + hex);
        Assert.Equal(unit, report.Timeout.Unit);
        Assert.Equal(value, report.Timeout.Value);
        Assert.Equal(report.Timeout, CcTest.Values(report)[ProtectionCc.TimeoutValue()]);
        Assert.Equal("750B" + hex, CcTest.Hex(report));
    }

    [Fact]
    public void Timeout_set_and_get()
    {
        Assert.Equal("75091E", CcTest.Hex(new ProtectionTimeoutSet(new ProtectionTimeout(30, ProtectionTimeoutUnit.Seconds))));
        Assert.Equal("75093C", CcTest.Hex(new ProtectionTimeoutSet(new ProtectionTimeout(90, ProtectionTimeoutUnit.Seconds)))); // clamped to 60
        Assert.Equal("750941", CcTest.Hex(new ProtectionTimeoutSet(new ProtectionTimeout(2, ProtectionTimeoutUnit.Minutes))));
        Assert.Equal("75093C", CcTest.Hex(new ProtectionTimeoutSet(new ProtectionTimeout(1, ProtectionTimeoutUnit.Minutes)))); // minutes start at 2
        Assert.Equal("7509FE", CcTest.Hex(new ProtectionTimeoutSet(new ProtectionTimeout(500, ProtectionTimeoutUnit.Minutes))));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("75093D").Reason); // 0x3D-0x40 are reserved
        Assert.NotNull(CcTest.Parse<UnknownCommand>("750B40").Reason);
        Assert.Equal("7509FF", CcTest.Hex(new ProtectionTimeoutSet(ProtectionTimeout.Infinite)));
        Assert.Equal("750900", CcTest.Hex(new ProtectionTimeoutSet(new ProtectionTimeout(0, ProtectionTimeoutUnit.Minutes))));
        Assert.Equal(ProtectionTimeoutUnit.Infinite, CcTest.Parse<ProtectionTimeoutSet>("7509FF").Timeout.Unit);
        Assert.Equal("750A", CcTest.Hex(new ProtectionTimeoutGet()));
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.Protection)!;
        var local = Assert.IsType<ProtectionSet>(def.SetValue!(ProtectionCc.LocalProtectionStateValue(), 2, ValueSetOptions.None));
        Assert.Equal("75010200", CcTest.Hex(local));
        var rf = Assert.IsType<ProtectionSet>(def.SetValue(ProtectionCc.RfProtectionStateValue(), 1, ValueSetOptions.None));
        Assert.Equal("75010001", CcTest.Hex(rf));
        var excl = Assert.IsType<ProtectionExclusiveControlSet>(def.SetValue(ProtectionCc.ExclusiveControlNodeIdValue(), 3, ValueSetOptions.None));
        Assert.Equal(3, excl.ExclusiveControlNodeId);
        Assert.Throws<ArgumentException>(() => def.SetValue(ProtectionCc.LocalProtectionStateValue(), "x", ValueSetOptions.None));
        Assert.Null(def.SetValue(ProtectionCc.TimeoutValue(), ProtectionTimeout.Infinite, ValueSetOptions.None));

        Assert.IsType<ProtectionGet>(def.PollValue!(ProtectionCc.LocalProtectionStateValue()));
        Assert.IsType<ProtectionGet>(def.PollValue(ProtectionCc.RfProtectionStateValue()));
        Assert.IsType<ProtectionExclusiveControlGet>(def.PollValue(ProtectionCc.ExclusiveControlNodeIdValue()));
        Assert.Null(def.PollValue(ProtectionCc.TimeoutValue()));
        Assert.Null(def.CurrentValueFor);
    }

    [Fact]
    public async Task Interview_v2_limits_states_and_queries_timeout_and_exclusive_control()
    {
        var ctx = new FakeInterviewContextCsp(CommandClasses.Protection, 2, cmd => cmd switch
        {
            ProtectionSupportedGet => CcTest.Parse<ProtectionSupportedReport>("75050305000100"),
            ProtectionGet => CcTest.Parse<ProtectionReport>("75030000"),
            ProtectionTimeoutGet => CcTest.Parse<ProtectionTimeoutReport>("750B05"),
            ProtectionExclusiveControlGet => CcTest.Parse<ProtectionExclusiveControlReport>("750800"),
            _ => null,
        });
        Assert.True((await ProtectionCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(4, ctx.Sent.Count);
        Assert.Equal([0L, 2L], ctx.Metadata[ProtectionCc.LocalProtectionStateValue()].States!.Keys.Order());
        Assert.Equal([0L], ctx.Metadata[ProtectionCc.RfProtectionStateValue()].States!.Keys);
        Assert.Equal(5, ((ProtectionTimeout)ctx.Values[ProtectionCc.TimeoutValue()]!).Value);
        Assert.Equal(0, ctx.Values[ProtectionCc.ExclusiveControlNodeIdValue()]);
    }

    [Fact]
    public async Task Interview_v1_only_queries_the_state()
    {
        var ctx = new FakeInterviewContextCsp(CommandClasses.Protection, 1, cmd => cmd is ProtectionGet ? CcTest.Parse<ProtectionReport>("750301") : null);
        Assert.True((await ProtectionCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.IsType<ProtectionGet>(Assert.Single(ctx.Sent));
        Assert.Equal(1, ctx.Values[ProtectionCc.LocalProtectionStateValue()]);
    }

    [Fact]
    public void Setting_one_half_keeps_the_stored_other_half()
    {
        var def = CcRegistry.Get(CommandClasses.Protection)!;
        var options = new ValueSetOptions
        {
            StoredValues = new Dictionary<ValueId, object?>
            {
                [ProtectionCc.LocalProtectionStateValue(1)] = 2,
                [ProtectionCc.RfProtectionStateValue(1)] = 1,
            },
        };
        Assert.Equal("75010101", CcTest.Hex(def.SetValue!(ProtectionCc.LocalProtectionStateValue(1), 1, options)!));
        Assert.Equal("75010200", CcTest.Hex(def.SetValue(ProtectionCc.RfProtectionStateValue(1), 0, options)!));
    }

    [Fact]
    public void Reports_name_only_the_supported_states()
    {
        var stored = new Dictionary<ValueId, object?>
        {
            [ProtectionCc.SupportedLocalStatesValue()] = new[] { 0, 2 },
            [ProtectionCc.SupportedRfStatesValue()] = new[] { 0 },
        };
        var values = CcTest.Parse<ProtectionReport>("75030000").GetValues(id => stored.GetValueOrDefault(id)).ToList();
        Assert.Equal([0L, 2L], values[0].Metadata!.States!.Keys.Order());
        Assert.Equal([0L], values[1].Metadata!.States!.Keys);
    }
}
