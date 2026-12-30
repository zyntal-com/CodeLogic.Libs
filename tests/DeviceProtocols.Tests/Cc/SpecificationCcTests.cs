using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// The small command classes that zwave-js does not have. Bytes from the tables of the Z-Wave specification, Release 2024A.
public class SpecificationCcTests
{
    private static Task<CodeLogic.Core.Results.Result> Interview(CcDefinition def, Sg2InterviewContext ctx) =>
        def.Interviewer!.InterviewAsync(ctx, CancellationToken.None);

    [Theory]
    [InlineData(CommandClasses.AllSwitch, 1)]
    [InlineData(CommandClasses.PulseMeter, 1)]
    [InlineData(CommandClasses.HRVStatus, 1)]
    [InlineData(CommandClasses.HRVControl, 1)]
    [InlineData(CommandClasses.MoveToPositionWindowCovering, 1)]
    [InlineData(CommandClasses.Schedule, 4)]
    [InlineData(CommandClasses.SimpleAVControl, 4)]
    [InlineData(CommandClasses.SensorConfiguration, 1)]
    public void Registered_with_the_newest_version(CommandClasses cc, byte version)
    {
        Assert.Equal(version, CcRegistry.ImplementedVersion(cc));
        Assert.NotNull(CcRegistry.Get(cc)!.Interviewer);
    }

    [Fact]
    public async Task All_switch()
    {
        Assert.Equal("2704", CcTest.Hex(new AllSwitchOn()));
        Assert.Equal("2705", CcTest.Hex(new AllSwitchOff()));
        CcTest.Parse<AllSwitchOn>("2704");
        CcTest.Parse<AllSwitchOff>("2705");
        Assert.Empty(CcTest.Parse<AllSwitchReport>("270303").GetValues()); // reserved

        var ctx = new Sg2InterviewContext(CommandClasses.AllSwitch, 1, _ => "2703FF");
        Assert.True((await Interview(AllSwitchCc.Definition, ctx)).IsSuccess);
        Assert.Equal(255, ctx.Values[AllSwitchCc.Mode()]);
        Assert.Equal("270101", CcTest.Hex(AllSwitchCc.Definition.SetValue!(AllSwitchCc.Mode(), 1, ValueSetOptions.None)!));
        Assert.Throws<ArgumentException>(() => AllSwitchCc.Definition.SetValue!(AllSwitchCc.Mode(), 3, ValueSetOptions.None));
    }

    [Fact]
    public async Task Pulse_meter()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.PulseMeter, 1, _ => "3505FFFFFFFE");
        Assert.True((await Interview(PulseMeterCc.Definition, ctx)).IsSuccess);
        Assert.Equal("3504", CcTest.Hex(ctx.Sent.Single()));
        Assert.Equal(4294967294u, ctx.Values[PulseMeterCc.PulseCount()]);
        Assert.Equal("350500000102", CcTest.Hex(new PulseMeterReport(258)));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("3505000001").Reason);
    }

    [Fact]
    public async Task Move_to_position()
    {
        var def = MoveToPositionWindowCoveringCc.Definition;
        var ctx = new Sg2InterviewContext(CommandClasses.MoveToPositionWindowCovering, 1, _ => "5103FF");
        Assert.True((await Interview(def, ctx)).IsSuccess);
        Assert.Equal("5102", CcTest.Hex(ctx.Sent.Single()));
        Assert.Equal(99, ctx.Values[MoveToPositionWindowCoveringCc.CurrentValue()]);
        Assert.True(ctx.Metadata[MoveToPositionWindowCoveringCc.TargetValue()].Writeable);
        Assert.Empty(CcTest.Parse<MoveToPositionReport>("510364").GetValues()); // reserved

        var target = MoveToPositionWindowCoveringCc.TargetValue();
        Assert.Equal("510132", CcTest.Hex(def.SetValue!(target, 50, ValueSetOptions.None)!));
        Assert.Throws<ArgumentException>(() => def.SetValue!(target, 100, ValueSetOptions.None));
        Assert.Equal(MoveToPositionWindowCoveringCc.CurrentValue(), def.CurrentValueFor!(target));
    }

    [Fact]
    public async Task Sensor_configuration()
    {
        // 10.25 °C, the example of section 2.2.98.4
        Assert.Equal("9E010001420401", CcTest.Hex(new SensorConfigurationSet(1, 10.25)));
        Assert.Equal("9E0180010100", CcTest.Hex(SensorConfigurationSet.ToDefault(1)));
        Assert.Equal("9E0140030100", CcTest.Hex(SensorConfigurationSet.ToCurrentValue(3)));
        Assert.True(CcTest.Parse<SensorConfigurationSet>("9E01800100").UsesDefault);

        var ctx = new Sg2InterviewContext(CommandClasses.SensorConfiguration, 1, _ => "9E03030964"); // 100 lux
        Assert.True((await Interview(SensorConfigurationCc.Definition, ctx)).IsSuccess);
        Assert.Equal("9E02", CcTest.Hex(ctx.Sent.Single()));
        Assert.Equal(100d, ctx.Values[SensorConfigurationCc.TriggerValue(3)]);
        Assert.Equal("Lux", ctx.Metadata[SensorConfigurationCc.TriggerValue(3)].Unit);

        // A new value keeps the scale of the reported one.
        var set = SensorConfigurationCc.Definition.SetValue!;
        var options = new ValueSetOptions { StoredValues = ctx.Values };
        Assert.Equal("9E0100030932", CcTest.Hex(set(SensorConfigurationCc.TriggerValue(3), 50, options)!));
        Assert.Equal("9E0180030100", CcTest.Hex(set(SensorConfigurationCc.RestoreDefault(3), true, options)!));
        Assert.Throws<ArgumentException>(() => set(SensorConfigurationCc.UseCurrentValue(3), false, options));
    }

    [Fact]
    public void AV_control_commands()
    {
        Assert.Equal("9401070000000003", CcTest.Hex(new SimpleAVControlSet(SimpleAVKeyAction.KeyDown, [3], 7)));
        Assert.Equal("940108010000000300C8", CcTest.Hex(new SimpleAVControlSet(SimpleAVKeyAction.KeyUp, [3, 200], 8)));
        var parsed = CcTest.Parse<SimpleAVControlSet>("940108FA0000000300C8");
        Assert.Equal((8, SimpleAVKeyAction.KeepAlive), (parsed.SequenceNumber, parsed.Action));
        Assert.Equal([3, 200], parsed.Keys);
        Assert.Equal(39, (int)SimpleAVKey.Power);
        Assert.Equal(20, (int)SimpleAVKey.Stop);
        Assert.Equal("Key 377", SimpleAVControlCc.KeyName(377));
    }

    [Fact]
    public void AV_control_numbers_every_key_press_but_not_a_repeated_frame()
    {
        var first = new SimpleAVControlSet(SimpleAVKey.Mute);
        var second = new SimpleAVControlSet(SimpleAVKey.Mute);
        Assert.NotEqual(first.SequenceNumber, second.SequenceNumber);
        Assert.Equal(CcTest.Hex(first), CcTest.Hex(first));
    }

    [Fact]
    public async Task AV_control_interview_joins_the_reports()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.SimpleAVControl, 4, c => c switch
        {
            SimpleAVControlGet => "940302",
            SimpleAVControlSupportedGet { ReportNumber: 1 } => "9405010780", // keys 1, 2, 3, 16
            SimpleAVControlSupportedGet { ReportNumber: 2 } => "94050201", // key 17
            _ => null,
        });
        Assert.True((await Interview(SimpleAVControlCc.Definition, ctx)).IsSuccess);
        Assert.Equal([1, 2, 3, 16, 17], Assert.IsAssignableFrom<IReadOnlyList<int>>(ctx.Values[SimpleAVControlCc.SupportedKeys()]));
        var key = ctx.Metadata[SimpleAVControlCc.Key()];
        Assert.False(key.Readable);
        Assert.Equal("VolumeUp", key.States![3]);
        var press = Assert.IsType<SimpleAVControlSet>(SimpleAVControlCc.Definition.SetValue!(SimpleAVControlCc.Key(), 3, ValueSetOptions.None));
        Assert.Equal([3], press.Keys);

        // A lost report must not shift the keys of the next one.
        var lost = new Sg2InterviewContext(CommandClasses.SimpleAVControl, 4, c => c is SimpleAVControlGet ? "940302" : c is SimpleAVControlSupportedGet { ReportNumber: 2 } ? "94050201" : null);
        Assert.True((await Interview(SimpleAVControlCc.Definition, lost)).IsFailure);
        Assert.False(lost.Values.ContainsKey(SimpleAVControlCc.SupportedKeys()));
    }
}
