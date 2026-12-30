using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class DoorLockCcTests
{
    [Fact]
    public void Operation_get_and_set_serialize()
    {
        Assert.Equal("6202", CcTest.Hex(new DoorLockOperationGet()));
        Assert.Equal("620120", CcTest.Hex(new DoorLockOperationSet(DoorLockMode.OutsideUnsecured)));
        Assert.Throws<ArgumentException>(() => new DoorLockOperationSet(DoorLockMode.Unknown));
        Assert.Equal(DoorLockMode.Secured, CcTest.Parse<DoorLockOperationSet>("6201FF").Mode);
        CcTest.Parse<UnknownCommand>("6201FE");
    }

    [Fact]
    public void Operation_report_v1_to_v3()
    {
        var cc = CcTest.Parse<DoorLockOperationReport>("62031182023214");
        Assert.Equal(DoorLockMode.InsideUnsecuredWithTimeout, cc.CurrentMode);
        Assert.Equal([false, false, false, true], cc.OutsideHandlesCanOpenDoor);
        Assert.Equal([false, true, false, false], cc.InsideHandlesCanOpenDoor);
        Assert.Equal(50 * 60 + 20, cc.LockTimeout);
        Assert.Equal("open", cc.LatchStatus);
        Assert.Equal("unlocked", cc.BoltStatus);
        Assert.Equal("open", cc.DoorStatus);
        Assert.Null(cc.TargetMode);
        Assert.Null(cc.Duration);
        Assert.Equal("62031182023214", CcTest.Hex(cc));

        var values = CcTest.Values(cc);
        Assert.Equal((int)DoorLockMode.InsideUnsecuredWithTimeout, values[DoorLockCc.CurrentMode()]);
        Assert.Equal(3020, values[DoorLockCc.Value("lockTimeout")]);
        Assert.Equal("unlocked", values[DoorLockCc.BoltStatus()]);
        Assert.False(values.ContainsKey(DoorLockCc.TargetMode()));
        Assert.False(values.ContainsKey(DoorLockCc.DurationValue()));
    }

    [Fact]
    public void Operation_report_v4()
    {
        var cc = CcTest.Parse<DoorLockOperationReport>("6203204F0500FEFF01");
        Assert.Equal(DoorLockMode.OutsideUnsecured, cc.CurrentMode);
        Assert.Equal([false, false, true, false], cc.OutsideHandlesCanOpenDoor);
        Assert.Equal([true, true, true, true], cc.InsideHandlesCanOpenDoor);
        Assert.Null(cc.LockTimeout);
        Assert.Equal("closed", cc.LatchStatus);
        Assert.Equal("locked", cc.BoltStatus);
        Assert.Equal("closed", cc.DoorStatus);
        Assert.Equal(DoorLockMode.Secured, cc.TargetMode);
        Assert.Equal(TimeSpan.FromSeconds(1), cc.Duration!.Value.Value);
        Assert.Equal("6203204F05FEFEFF01", CcTest.Hex(cc));

        var values = cc.GetValues().ToDictionary(v => v.Id);
        Assert.Equal(0xFF, values[DoorLockCc.TargetMode()].Value);
        Assert.True(values[DoorLockCc.TargetMode()].Metadata!.Writeable);
        Assert.Equal("Remaining duration until target lock mode", values[DoorLockCc.DurationValue()].Metadata!.Label);
        Assert.False(values.ContainsKey(DoorLockCc.Value("lockTimeout")));
        Assert.True(new DoorLockOperationGet().IsExpectedReport(cc));
    }

    [Fact]
    public void Configuration_report_v1_to_v3()
    {
        Assert.Equal("6205", CcTest.Hex(new DoorLockConfigurationGet()));
        var cc = CcTest.Parse<DoorLockConfigurationReport>("620602823214");
        Assert.Equal(DoorLockOperationType.Timed, cc.OperationType);
        Assert.Equal([false, false, false, true], cc.OutsideHandlesCanOpenDoorConfiguration);
        Assert.Equal([false, true, false, false], cc.InsideHandlesCanOpenDoorConfiguration);
        Assert.Equal(50 * 60 + 20, cc.LockTimeoutConfiguration);
        Assert.Null(cc.AutoRelockTime);
        Assert.Null(cc.HoldAndReleaseTime);
        Assert.Null(cc.TwistAssist);
        Assert.Null(cc.BlockToBlock);
        Assert.Equal("620602823214", CcTest.Hex(cc));
        Assert.True(new DoorLockConfigurationGet().IsExpectedReport(cc));

        var values = CcTest.Values(cc);
        Assert.Equal(2, values[DoorLockCc.Value("operationType")]);
        Assert.Equal(3020, values[DoorLockCc.Value("lockTimeoutConfiguration")]);
        Assert.False(values.ContainsKey(DoorLockCc.Value("autoRelockTime")));
    }

    [Theory]
    [InlineData("620601823214")] // constant
    [InlineData("62060182FF14")] // invalid minutes
    [InlineData("6206018214FF")] // invalid seconds
    [InlineData("62060282FE14")] // timed, invalid minutes
    public void Configuration_report_ignores_invalid_timeouts(string hex) =>
        Assert.Null(CcTest.Parse<DoorLockConfigurationReport>(hex).LockTimeoutConfiguration);

    [Fact]
    public void Configuration_report_v4()
    {
        var cc = CcTest.Parse<DoorLockConfigurationReport>("620602823214FF01020301");
        Assert.Equal(0xFF01, cc.AutoRelockTime);
        Assert.Equal(0x0203, cc.HoldAndReleaseTime);
        Assert.True(cc.TwistAssist);
        Assert.False(cc.BlockToBlock);
        Assert.Equal("620602823214FF01020301", CcTest.Hex(cc));
        var values = CcTest.Values(cc);
        Assert.Equal(0xFF01, values[DoorLockCc.Value("autoRelockTime")]);
        Assert.Equal(false, values[DoorLockCc.Value("blockToBlock")]);
    }

    [Fact]
    public void Configuration_set_v4()
    {
        var cc = new DoorLockConfigurationSet(DoorLockOperationType.Timed, [false, true, true, true], [true, false, true, false],
            60 * 15 + 18, autoRelockTime: 0xFEFD, twistAssist: true);
        Assert.Equal("620402E50F12FEFD000001", CcTest.Hex(cc));
        Assert.Equal("620401FFFEFE0000000000", CcTest.Hex(new DoorLockConfigurationSet(DoorLockOperationType.Constant, [true, true, true, true], [true, true, true, true])));

        var parsed = CcTest.Parse<DoorLockConfigurationSet>("620402E50F12FEFD000001");
        Assert.Equal(918, parsed.LockTimeoutConfiguration);
        Assert.Equal(0xFEFD, parsed.AutoRelockTime);
        Assert.Equal(0, parsed.HoldAndReleaseTime);
        Assert.True(parsed.TwistAssist);
    }

    [Fact]
    public void Capabilities()
    {
        Assert.Equal("6207", CcTest.Hex(new DoorLockCapabilitiesGet()));
        var cc = CcTest.Parse<DoorLockCapabilitiesReport>("6208010603" + "0010FF" + "00070A");
        Assert.Equal([DoorLockOperationType.Constant, DoorLockOperationType.Timed], cc.SupportedOperationTypes);
        Assert.Equal([DoorLockMode.Unsecured, DoorLockMode.InsideUnsecured, DoorLockMode.Secured], cc.SupportedDoorLockModes);
        Assert.True(cc.LatchSupported);
        Assert.True(cc.BoltSupported);
        Assert.True(cc.DoorSupported);
        Assert.True(cc.AutoRelockSupported);
        Assert.False(cc.HoldAndReleaseSupported);
        Assert.True(cc.TwistAssistSupported);
        Assert.False(cc.BlockToBlockSupported);
        Assert.Equal("62080106030010FF00070A", CcTest.Hex(cc));
        Assert.True(new DoorLockCapabilitiesGet().IsExpectedReport(cc));

        var values = CcTest.Values(cc);
        Assert.Equal(true, values[DoorLockCc.Value("autoRelockSupported")]);
        Assert.Equal(false, values[DoorLockCc.Value("blockToBlockSupported")]);
        Assert.Equal(cc.SupportedOutsideHandles, values[DoorLockCc.Value("supportedOutsideHandles")]);
        CcTest.Parse<UnknownCommand>("620801060300");
    }

    [Fact]
    public void Set_value_poll_and_current_value_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.DoorLock)!;
        Assert.Equal(4, def.ImplementedVersion);
        Assert.Equal(DoorLockMode.Secured, Assert.IsType<DoorLockOperationSet>(def.SetValue!(DoorLockCc.TargetMode(), 255, ValueSetOptions.None)).Mode);
        Assert.Throws<ArgumentException>(() => def.SetValue(DoorLockCc.TargetMode(), 254, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(DoorLockCc.TargetMode(), "x", ValueSetOptions.None));
        Assert.Null(def.SetValue(DoorLockCc.CurrentMode(), 255, ValueSetOptions.None));

        Assert.IsType<DoorLockOperationGet>(def.PollValue!(DoorLockCc.BoltStatus()));
        Assert.IsType<DoorLockOperationGet>(def.PollValue(DoorLockCc.Value("lockTimeout")));
        Assert.IsType<DoorLockConfigurationGet>(def.PollValue(DoorLockCc.Value("twistAssist")));
        Assert.Null(def.PollValue(DoorLockCc.DoorSupported()));
        Assert.Equal(DoorLockCc.CurrentMode(1), def.CurrentValueFor!(DoorLockCc.TargetMode(1)));
    }

    [Fact]
    public async Task V4_interview_uses_the_capabilities()
    {
        var ctx = new SpecializedGroup1InterviewContext(CommandClasses.DoorLock, 4, cc => cc switch
        {
            DoorLockCapabilitiesGet => "6208010603" + "0010FF" + "00" + "06" + "0A",
            DoorLockConfigurationGet => "620601FFFEFE",
            DoorLockOperationGet => "6203FF0002FEFE",
            _ => null,
        });
        var result = await CcRegistry.Get(CommandClasses.DoorLock)!.Interviewer!.InterviewAsync(ctx, CancellationToken.None);
        Assert.True(result.IsSuccess);
        Assert.Equal(false, ctx.Values[DoorLockCc.DoorSupported()]);
        Assert.Equal(true, ctx.Values[DoorLockCc.BoltSupported()]);
        Assert.False(ctx.Metadata.ContainsKey(DoorLockCc.DoorStatus()));
        Assert.True(ctx.Metadata.ContainsKey(DoorLockCc.BoltStatus()));
        Assert.Equal(3, ctx.Metadata[DoorLockCc.TargetMode()].States!.Count);
        Assert.True(ctx.Metadata.ContainsKey(DoorLockCc.Value("autoRelockTime")));
        Assert.False(ctx.Metadata.ContainsKey(DoorLockCc.Value("holdAndReleaseTime")));
        Assert.Equal((int)DoorLockMode.Secured, ctx.Values[DoorLockCc.CurrentMode()]);
        Assert.Equal(1, ctx.Values[DoorLockCc.Value("operationType")]);
    }

    [Fact]
    public async Task V1_interview_assumes_all_sensors()
    {
        var ctx = new SpecializedGroup1InterviewContext(CommandClasses.DoorLock, 1, _ => null);
        var result = await CcRegistry.Get(CommandClasses.DoorLock)!.Interviewer!.InterviewAsync(ctx, CancellationToken.None);
        Assert.True(result.IsSuccess);
        Assert.Equal(true, ctx.Values[DoorLockCc.DoorSupported()]);
        Assert.True(ctx.Metadata.ContainsKey(DoorLockCc.LatchStatus()));
        Assert.DoesNotContain(ctx.Sent, c => c is DoorLockCapabilitiesGet);
    }

    [Fact]
    public void Configuration_set_from_stored_values()
    {
        var stored = new Dictionary<ValueId, object?>
        {
            [DoorLockCc.Value("operationType")] = 2,
            [DoorLockCc.Value("lockTimeoutConfiguration")] = 30,
            [DoorLockCc.Value("outsideHandlesCanOpenDoorConfiguration")] = new[] { true, false, false, false },
            [DoorLockCc.Value("holdAndReleaseTime")] = 5,
        };
        var set = DoorLockCc.CreateConfigurationSet(DoorLockCc.Value("autoRelockTime"), 120, id => stored.GetValueOrDefault(id));
        Assert.Equal(DoorLockOperationType.Timed, set.OperationType);
        Assert.Equal(30, set.LockTimeoutConfiguration);
        Assert.Equal(120, set.AutoRelockTime);
        Assert.Equal(5, set.HoldAndReleaseTime);
        Assert.Equal([true, false, false, false], set.OutsideHandlesCanOpenDoorConfiguration);
        Assert.Equal([true, true, true, true], set.InsideHandlesCanOpenDoorConfiguration);
        Assert.Equal("6204021F001E00780005" + "00", CcTest.Hex(set));
        Assert.Throws<ArgumentException>(() => DoorLockCc.CreateConfigurationSet(DoorLockCc.CurrentMode(), 1, _ => null));
    }

    private static Dictionary<ValueId, object?> Stored(CL.DeviceProtocols.Protocols.ZWave.Cc.CommandClass report, Dictionary<ValueId, object?> stored) =>
        SpecializedGroup1InterviewContext.Persist(report, id => stored.GetValueOrDefault(id)).ToDictionary(v => v.Id, v => v.Value);

    [Fact]
    public void Target_mode_must_be_a_known_mode()
    {
        var def = CcRegistry.Get(CommandClasses.DoorLock)!;
        // A cast to a byte would turn 256 into 0: unsecured.
        Assert.Throws<ArgumentException>(() => def.SetValue!(DoorLockCc.TargetMode(), 256, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue!(DoorLockCc.TargetMode(), 2, ValueSetOptions.None));
    }

    [Fact]
    public void Status_sensors_are_only_stored_when_supported()
    {
        var report = CcTest.Parse<DoorLockOperationReport>("6203FF0002FEFE", 4);
        Assert.Equal("open", CcTest.Values(report)[DoorLockCc.DoorStatus()]); // without stored values: everything
        var stored = Stored(report, new() { [DoorLockCc.DoorSupported()] = false, [DoorLockCc.BoltSupported()] = true });
        Assert.Equal("unlocked", stored[DoorLockCc.BoltStatus()]);
        Assert.False(stored.ContainsKey(DoorLockCc.DoorStatus()));
        Assert.False(stored.ContainsKey(DoorLockCc.LatchStatus()));
        Assert.Equal(255, stored[DoorLockCc.CurrentMode()]);
    }

    [Fact]
    public void Version_4_settings_are_only_stored_when_supported()
    {
        var report = CcTest.Parse<DoorLockConfigurationReport>("620602823214FF01020301", 4);
        var stored = Stored(report, new() { [DoorLockCc.Value("autoRelockSupported")] = true, [DoorLockCc.Value("twistAssistSupported")] = false });
        Assert.Equal(0xFF01, stored[DoorLockCc.Value("autoRelockTime")]);
        Assert.False(stored.ContainsKey(DoorLockCc.Value("holdAndReleaseTime")));
        Assert.False(stored.ContainsKey(DoorLockCc.Value("twistAssist")));
        Assert.False(stored.ContainsKey(DoorLockCc.Value("blockToBlock")));
        Assert.Equal(2, stored[DoorLockCc.Value("operationType")]);
    }

    [Fact]
    public async Task Reports_keep_the_states_the_lock_supports()
    {
        var ctx = new SpecializedGroup1InterviewContext(CommandClasses.DoorLock, 4, cc => cc switch
        {
            DoorLockCapabilitiesGet => "6208" + "0102" + "03" + "0010FF" + "00" + "02" + "00", // constant only, three modes, bolt
            DoorLockConfigurationGet => "620601FFFEFE",
            DoorLockOperationGet => "6203000002FEFEFF05", // carries the target mode
            _ => null,
        });
        await CcRegistry.Get(CommandClasses.DoorLock)!.Interviewer!.InterviewAsync(ctx, CancellationToken.None);
        Assert.Equal(255, ctx.Values[DoorLockCc.TargetMode()]);
        Assert.Equal([0L, 0x10L, 0xFFL], ctx.Metadata[DoorLockCc.TargetMode()].States!.Keys.Order());
        Assert.Equal([1L], ctx.Metadata[DoorLockCc.Value("operationType")].States!.Keys);
        Assert.Equal("unlocked", ctx.Values[DoorLockCc.BoltStatus()]);
        Assert.False(ctx.Values.ContainsKey(DoorLockCc.DoorStatus()));
    }

    [Fact]
    public void Configuration_values_are_set_with_the_stored_configuration()
    {
        var def = CcRegistry.Get(CommandClasses.DoorLock)!;
        var stored = new Dictionary<ValueId, object?>
        {
            [DoorLockCc.Value("operationType")] = 2,
            [DoorLockCc.Value("lockTimeoutConfiguration")] = 30,
            [DoorLockCc.Value("outsideHandlesCanOpenDoorConfiguration")] = new[] { true, false, false, false },
            [DoorLockCc.Value("insideHandlesCanOpenDoorConfiguration")] = new[] { true, true, true, true },
        };
        var options = new ValueSetOptions { StoredValues = stored };
        Assert.Equal("6204021F001E0078000000", CcTest.Hex(def.SetValue!(DoorLockCc.Value("autoRelockTime"), 120, options)!));
        Assert.Equal("6204021F001E0000000002", CcTest.Hex(def.SetValue(DoorLockCc.Value("blockToBlock"), true, options)!));
        Assert.Throws<ArgumentException>(() => def.SetValue(DoorLockCc.Value("operationType"), 3, options));
        Assert.Throws<ArgumentException>(() => def.SetValue(DoorLockCc.Value("autoRelockTime"), 65536, options));
        Assert.Throws<ArgumentException>(() => def.SetValue(DoorLockCc.Value("lockTimeoutConfiguration"), 15240, options));
        Assert.Throws<ArgumentException>(() => def.SetValue(DoorLockCc.Value("outsideHandlesCanOpenDoorConfiguration"), new[] { true }, options));

        // A configuration that is not (completely) known is not made up.
        stored.Remove(DoorLockCc.Value("outsideHandlesCanOpenDoorConfiguration"));
        Assert.Throws<ArgumentException>(() => def.SetValue(DoorLockCc.Value("autoRelockTime"), 120, options));
        Assert.Throws<ArgumentException>(() => def.SetValue(DoorLockCc.Value("autoRelockTime"), 120, ValueSetOptions.None));
        Assert.Equal("620401FFFEFE0000000000", CcTest.Hex(def.SetValue(DoorLockCc.Value("operationType"), 1, ValueSetOptions.None)!));
    }
}
