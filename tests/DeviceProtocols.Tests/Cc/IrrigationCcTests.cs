using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class IrrigationCcTests
{
    private static readonly IrrigationValveId Master = IrrigationValveId.Master;
    private static IrrigationValveId Zone(byte n) => IrrigationValveId.ForZone(n);

    [Fact]
    public void System_info()
    {
        Assert.Equal("6B01", CcTest.Hex(new IrrigationSystemInfoGet()));
        var report = CcTest.Parse<IrrigationSystemInfoReport>("6B020105021F");
        Assert.True(new IrrigationSystemInfoGet().IsExpectedReport(report));
        Assert.True(report.SupportsMasterValve);
        Assert.Equal(5, report.NumValves);
        Assert.Equal(2, report.NumValveTables);
        Assert.Equal(15, report.MaxValveTableSize);
        var values = CcTest.Values(report);
        Assert.Equal(5, values[IrrigationCc.NumValves()]);
        Assert.Equal(true, values[IrrigationCc.SupportsMasterValve()]);
        Assert.Equal(15, values[IrrigationCc.MaxValveTableSize()]);
        Assert.Equal("6B020105020F", CcTest.Hex(report));
    }

    [Fact]
    public void System_status()
    {
        Assert.Equal("6B03", CcTest.Hex(new IrrigationSystemStatusGet()));
        var report = CcTest.Parse<IrrigationSystemStatusReport>("6B0418030164013200050103");
        Assert.Equal(24, report.SystemVoltage);
        Assert.True(report.FlowSensorActive);
        Assert.True(report.PressureSensorActive);
        Assert.Equal(100, report.Flow);
        Assert.Equal(50, report.Pressure);
        Assert.True(report.ErrorNotProgrammed);
        Assert.False(report.ErrorEmergencyShutdown);
        Assert.True(report.ErrorHighPressure);
        Assert.True(report.MasterValveOpen);
        Assert.Equal((byte)3, report.FirstOpenZoneId);
        var values = CcTest.Values(report);
        Assert.Equal(100.0, values[IrrigationCc.SystemValue("flow")]);
        Assert.Equal(3, values[IrrigationCc.SystemValue("firstOpenZoneId")]);
        Assert.Equal(24, values[IrrigationCc.SystemValue("systemVoltage")]);
        Assert.Equal("6B0418030164013200050103", CcTest.Hex(report));

        // Inactive sensors and no open zone leave those values out.
        var idle = CcTest.Parse<IrrigationSystemStatusReport>("6B0418000164013200000000");
        Assert.Null(idle.Flow);
        Assert.Null(idle.Pressure);
        Assert.Null(idle.FirstOpenZoneId);
        Assert.False(CcTest.Values(idle).ContainsKey(IrrigationCc.SystemValue("flow")));
        Assert.False(CcTest.Values(idle).ContainsKey(IrrigationCc.SystemValue("firstOpenZoneId")));

        // Flow must use scale 0; the trailing 4 bytes are required.
        Assert.NotNull(CcTest.Parse<UnknownCommand>("6B0418030964013200050103").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("6B04180301640132000501").Reason);
    }

    [Fact]
    public void System_config()
    {
        var config = new IrrigationSystemConfig(10, 500, 100, 1, 0);
        Assert.Equal("6B050A0201F4016481", CcTest.Hex(new IrrigationSystemConfigSet(config)));
        Assert.Equal("6B050A0201F4016400", CcTest.Hex(new IrrigationSystemConfigSet(config with { RainSensorPolarity = null, MoistureSensorPolarity = null })));
        Assert.Equal(config, CcTest.Parse<IrrigationSystemConfigSet>("6B050A0201F4016481").Config);
        Assert.Equal("6B06", CcTest.Hex(new IrrigationSystemConfigGet()));

        var report = CcTest.Parse<IrrigationSystemConfigReport>("6B070A0201F4016483");
        Assert.True(new IrrigationSystemConfigGet().IsExpectedReport(report));
        Assert.Equal(new IrrigationSystemConfig(10, 500, 100, 1, 1), report.Config);
        var values = CcTest.Values(report);
        Assert.Equal(10, values[IrrigationCc.SystemValue("masterValveDelay")]);
        Assert.Equal(500.0, values[IrrigationCc.SystemValue("highPressureThreshold")]);
        Assert.Equal(1, values[IrrigationCc.SystemValue("moistureSensorPolarity")]);
        // Without the valid bit the polarities are unknown.
        Assert.Equal(3, CcTest.Values(CcTest.Parse<IrrigationSystemConfigReport>("6B070A0201F4016403")).Count);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("6B070A0201F40164").Reason);
    }

    [Fact]
    public void Valve_info()
    {
        Assert.Equal("6B080101", CcTest.Hex(new IrrigationValveInfoGet(Master)));
        Assert.Equal("6B080003", CcTest.Hex(new IrrigationValveInfoGet(Zone(3))));
        Assert.Equal(Zone(3), CcTest.Parse<IrrigationValveInfoGet>("6B080003").ValveId);

        var master = CcTest.Parse<IrrigationValveInfoReport>("6B0903010A3F");
        Assert.True(new IrrigationValveInfoGet(Master).IsExpectedReport(master));
        Assert.False(new IrrigationValveInfoGet(Zone(1)).IsExpectedReport(master));
        Assert.True(master.Connected);
        Assert.Equal(100, master.NominalCurrent);
        Assert.True(master.ErrorLowFlow);
        var values = CcTest.Values(master);
        Assert.Equal(true, values[IrrigationCc.ValveValue(Master, "valveConnected")]);
        Assert.Equal(100, values[IrrigationCc.ValveValue(Master, "nominalCurrent")]);
        Assert.Equal(true, values[IrrigationCc.ValveValue(Master, "errorMaximumFlow")]);
        Assert.Equal("Master valve: Connected", master.GetValues().First().Metadata!.Label);
        Assert.Equal("6B0903010A3F", CcTest.Hex(master));

        var zone = CcTest.Parse<IrrigationValveInfoReport>("6B0902020508");
        Assert.Equal(Zone(2), zone.ValveId);
        Assert.Null(zone.ErrorMaximumFlow); // flow errors only for the master valve
        Assert.Equal(5, CcTest.Values(zone).Count);
        Assert.Equal("Valve 002: Connected", zone.GetValues().First().Metadata!.Label);
        Assert.Equal(new ValueId(CommandClasses.Irrigation, 0, "2", "valveConnected"), zone.GetValues().First().Id);
    }

    [Fact]
    public void Valve_config()
    {
        var config = new IrrigationValveConfig(100, 50, 100, 80, 10, true, true);
        Assert.Equal("6B0A00010A050164015001 0A03".Replace(" ", "", StringComparison.Ordinal), CcTest.Hex(new IrrigationValveConfigSet(Zone(1), config)));
        var set = CcTest.Parse<IrrigationValveConfigSet>("6B0A01010A050164015001 0A03".Replace(" ", "", StringComparison.Ordinal));
        Assert.Equal(Master, set.ValveId);
        Assert.Equal(config, set.Config);
        Assert.Equal("6B0B0001", CcTest.Hex(new IrrigationValveConfigGet(Zone(1))));

        var report = CcTest.Parse<IrrigationValveConfigReport>("6B0C00040A050164015001 0A01".Replace(" ", "", StringComparison.Ordinal));
        Assert.True(new IrrigationValveConfigGet(Zone(4)).IsExpectedReport(report));
        Assert.Equal(config with { UseMoistureSensor = false }, report.Config);
        var values = CcTest.Values(report);
        Assert.Equal(100, values[IrrigationCc.ValveValue(Zone(4), "nominalCurrentHighThreshold")]);
        Assert.Equal(80.0, values[IrrigationCc.ValveValue(Zone(4), "highFlowThreshold")]);
        Assert.Equal(false, values[IrrigationCc.ValveValue(Zone(4), "useMoistureSensor")]);
        Assert.Equal(7, values.Count);
        Assert.Equal("6B0C00040A0501640150010A01", CcTest.Hex(report));
    }

    [Fact]
    public void Valve_run_tables_and_shutoff()
    {
        Assert.Equal("6B0D0002012C", CcTest.Hex(new IrrigationValveRun(Zone(2), 300)));
        Assert.Equal("6B0D01010000", CcTest.Hex(new IrrigationValveRun(Master, 0)));
        var run = CcTest.Parse<IrrigationValveRun>("6B0D0002012C");
        Assert.Equal(Zone(2), run.ValveId);
        Assert.Equal(300, run.Duration);

        IrrigationValveTableEntry[] entries = [new(1, 60), new(2, 0)];
        Assert.Equal("6B0E0101003C020000", CcTest.Hex(new IrrigationValveTableSet(1, entries)));
        Assert.Equal(entries, CcTest.Parse<IrrigationValveTableSet>("6B0E0101003C020000").Entries);
        var get = new IrrigationValveTableGet(1);
        Assert.Equal("6B0F01", CcTest.Hex(get));
        var report = CcTest.Parse<IrrigationValveTableReport>("6B100101003C020000");
        Assert.True(get.IsExpectedReport(report));
        Assert.False(new IrrigationValveTableGet(2).IsExpectedReport(report));
        Assert.Equal(entries, report.Entries);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("6B100101003C02").Reason);

        Assert.Equal("6B110102", CcTest.Hex(new IrrigationValveTableRun([1, 2])));
        Assert.Equal([1, 2], CcTest.Parse<IrrigationValveTableRun>("6B110102").TableIds);
        Assert.Throws<ArgumentException>(() => new IrrigationValveTableRun([]));

        Assert.Equal("6B12FF", CcTest.Hex(new IrrigationSystemShutoff()));
        Assert.Equal("6B1200", CcTest.Hex(new IrrigationSystemShutoff(0)));
        Assert.Equal((byte)5, CcTest.Parse<IrrigationSystemShutoff>("6B1205").Duration);
    }

    [Fact]
    public async Task Interview_creates_run_values_and_queries_valves()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.Irrigation, 1, get => get switch
        {
            IrrigationSystemInfoGet => "6B0201020104",
            IrrigationSystemConfigGet => "6B070A0201F4016400",
            IrrigationSystemStatusGet => "6B0418000164013200000000",
            IrrigationValveConfigGet { ValveId.IsMaster: true } => "6B0C01010A050164015001 0A03".Replace(" ", "", StringComparison.Ordinal),
            IrrigationValveInfoGet { ValveId.IsMaster: true } => "6B0903010A00",
            IrrigationValveInfoGet v => $"6B09020{v.ValveId.Zone}0A00",
            _ => null, // zone valve config: no response
        });
        Assert.True((await IrrigationCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(["6B01", "6B06", "6B03", "6B0B0101", "6B080101", "6B0B0001", "6B080001", "6B0B0002", "6B080002"], ctx.SentHex());
        Assert.Equal("Valve 002: Run duration", ctx.Metadata[IrrigationCc.ValveValue(Zone(2), "duration")].Label);
        Assert.True(ctx.Metadata[IrrigationCc.ValveValue(Zone(1), "startStop")].Writeable);
        Assert.False(ctx.Metadata[IrrigationCc.ShutoffSystem()].Readable);
        Assert.Equal(true, ctx.Values[IrrigationCc.ValveValue(Zone(2), "valveConnected")]);

        var none = new Sg2InterviewContext(CommandClasses.Irrigation, 1, _ => null);
        Assert.True((await IrrigationCc.Definition.Interviewer!.InterviewAsync(none, CancellationToken.None)).IsFailure);
        Assert.Equal(["6B01"], none.SentHex());
    }

    [Fact]
    public void Set_value_hook()
    {
        var def = CcRegistry.Get(CommandClasses.Irrigation)!;
        Assert.Equal(1, def.ImplementedVersion);
        var none = ValueSetOptions.None;

        var config = new IrrigationSystemConfig(5, 400, 50);
        Assert.Equal(config, Assert.IsType<IrrigationSystemConfigSet>(def.SetValue!(IrrigationCc.SystemValue("masterValveDelay"), config, none)).Config);
        Assert.Throws<ArgumentException>(() => def.SetValue(IrrigationCc.SystemValue("masterValveDelay"), 5, none));
        Assert.Equal((byte)0, Assert.IsType<IrrigationSystemShutoff>(def.SetValue(IrrigationCc.ShutoffSystem(), true, none)).Duration);

        var valveConfig = new IrrigationValveConfig(100, 50, 100, 80, 10, true, false);
        var vset = Assert.IsType<IrrigationValveConfigSet>(def.SetValue(IrrigationCc.ValveValue(Master, "maximumFlow"), valveConfig, none));
        Assert.Equal(Master, vset.ValveId);
        Assert.Throws<ArgumentException>(() => def.SetValue(IrrigationCc.ValveValue(Zone(1), "useRainSensor"), true, none));

        var stop = Assert.IsType<IrrigationValveRun>(def.SetValue(IrrigationCc.ValveValue(Zone(3), "startStop"), false, none));
        Assert.Equal(0, stop.Duration);
        Assert.Equal(Zone(3), stop.ValveId);
        Assert.Throws<ArgumentException>(() => def.SetValue(IrrigationCc.ValveValue(Zone(3), "startStop"), true, none));
        Assert.Equal(120, Assert.IsType<IrrigationValveRun>(def.SetValue(IrrigationCc.ValveValue(Zone(3), "startStop"), 120, none)).Duration);
        Assert.Null(def.SetValue(IrrigationCc.ValveValue(Zone(3), "duration"), 120, none));
        Assert.Throws<ArgumentException>(() => def.SetValue(new ValueId(CommandClasses.Irrigation, 0, "3"), 120, none));
        Assert.Null(def.SetValue(IrrigationCc.SystemValue("systemVoltage"), 1, none));
    }

    [Fact]
    public void Poll_value_hook()
    {
        var def = CcRegistry.Get(CommandClasses.Irrigation)!;
        Assert.IsType<IrrigationSystemStatusGet>(def.PollValue!(IrrigationCc.SystemValue("flow")));
        Assert.IsType<IrrigationSystemConfigGet>(def.PollValue(IrrigationCc.SystemValue("rainSensorPolarity")));
        Assert.Equal(Master, Assert.IsType<IrrigationValveInfoGet>(def.PollValue(IrrigationCc.ValveValue(Master, "valveConnected"))).ValveId);
        Assert.Equal(Zone(4), Assert.IsType<IrrigationValveConfigGet>(def.PollValue(IrrigationCc.ValveValue(Zone(4), "lowFlowThreshold"))).ValveId);
        Assert.Null(def.PollValue(IrrigationCc.ValveValue(Zone(4), "startStop")));
        Assert.Null(def.PollValue(IrrigationCc.NumValves()));
        Assert.Null(def.PollValue(new ValueId(CommandClasses.Irrigation, 0, "0", "valveConnected")));
    }

    [Fact]
    public void Set_value_fills_the_system_config_from_the_stored_values()
    {
        var def = IrrigationCc.Definition;
        var values = new Dictionary<ValueId, object?>();
        void Store(string hex)
        {
            foreach (var u in CcTest.Parse<IrrigationSystemConfigReport>(hex).GetValues()) values[u.Id] = u.Value;
        }
        var options = new ValueSetOptions { StoredValues = values };
        Store("6B070A0164013282"); // delay 10, 100 / 50 kPa, rain low, moisture high
        Assert.Equal("6B05050164013282", CcTest.Hex(def.SetValue!(IrrigationCc.SystemValue("masterValveDelay"), 5, options)!));
        Assert.Equal("6B050A0164013283", CcTest.Hex(def.SetValue(IrrigationCc.SystemValue("rainSensorPolarity"), 1, options)!));
        Assert.Throws<ArgumentException>(() => def.SetValue(IrrigationCc.SystemValue("masterValveDelay"), 256, options));
        Assert.Throws<ArgumentException>(() => def.SetValue(IrrigationCc.SystemValue("rainSensorPolarity"), 2, options));

        // Polarities the device reported as not valid stay not valid, but one cannot be set without the other.
        values.Clear();
        Store("6B070A0164013200");
        Assert.Equal("6B05050164013200", CcTest.Hex(def.SetValue(IrrigationCc.SystemValue("masterValveDelay"), 5, options)!));
        Assert.Throws<ArgumentException>(() => def.SetValue(IrrigationCc.SystemValue("rainSensorPolarity"), 1, options));
    }

    [Fact]
    public void Set_value_fills_the_valve_config_from_the_stored_values()
    {
        var def = IrrigationCc.Definition;
        var values = CcTest.Values(CcTest.Parse<IrrigationValveConfigReport>("6B0C00020A050164015001 0A01".Replace(" ", "", StringComparison.Ordinal)));
        var options = new ValueSetOptions { StoredValues = values };
        Assert.Equal("6B0A00020A050164015001" + "0A03", CcTest.Hex(def.SetValue!(IrrigationCc.ValveValue(Zone(2), "useMoistureSensor"), true, options)!));
        Assert.Equal("6B0A000214050164015001" + "0A01", CcTest.Hex(def.SetValue(IrrigationCc.ValveValue(Zone(2), "nominalCurrentHighThreshold"), 200, options)!));
        Assert.Throws<ArgumentException>(() => def.SetValue(IrrigationCc.ValveValue(Zone(2), "nominalCurrentHighThreshold"), 2560, options));
        // Another valve's configuration does not count.
        Assert.Throws<ArgumentException>(() => def.SetValue(IrrigationCc.ValveValue(Zone(1), "useMoistureSensor"), true, options));
    }

    [Fact]
    public void Starting_a_valve_uses_the_stored_duration()
    {
        var options = new ValueSetOptions { StoredValues = new Dictionary<ValueId, object?> { [IrrigationCc.ValveValue(Zone(3), "duration")] = 300 } };
        var def = IrrigationCc.Definition;
        Assert.Equal("6B0D0003012C", CcTest.Hex(def.SetValue!(IrrigationCc.ValveValue(Zone(3), "startStop"), true, options)!));
        Assert.Equal("6B0D00030000", CcTest.Hex(def.SetValue(IrrigationCc.ValveValue(Zone(3), "startStop"), false, options)!));
        Assert.Throws<ArgumentException>(() => def.SetValue(IrrigationCc.ValveValue(Zone(4), "startStop"), true, options));
    }
}
