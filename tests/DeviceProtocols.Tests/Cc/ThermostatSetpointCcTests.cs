using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class ThermostatSetpointCcTests
{
    [Fact]
    public void Set_serializes_type_and_float()
    {
        // Heating, 21.5 °C: precision 1, scale 0, size 2 → 0x22 00D7
        var set = new ThermostatSetpointSet(0x01, 21.5, 0);
        Assert.Equal("4301012200D7", CcTest.Hex(set));
        Assert.Equal("4301020949", CcTest.Hex(new ThermostatSetpointSet(0x02, 73, 1)));

        var parsed = CcTest.Parse<ThermostatSetpointSet>("4301012200D7");
        Assert.Equal(1, parsed.SetpointType);
        Assert.Equal(21.5, parsed.SetpointValue);
        Assert.Equal(0, parsed.Scale);
    }

    [Fact]
    public void Get_matches_only_the_same_setpoint_type()
    {
        var get = new ThermostatSetpointGet(0x02);
        Assert.Equal("430202", CcTest.Hex(get));
        Assert.True(get.IsExpectedReport(CcTest.Parse<ThermostatSetpointReport>("4303020119")));
        Assert.False(get.IsExpectedReport(CcTest.Parse<ThermostatSetpointReport>("4303010119")));
        Assert.Equal(2, CcTest.Parse<ThermostatSetpointGet>("4302F2").SetpointType);
    }

    [Fact]
    public void Report_stores_setpoint_unit_and_scale()
    {
        var report = CcTest.Parse<ThermostatSetpointReport>("4303010949");
        Assert.Equal(1, report.Type);
        Assert.Equal(73, report.SetpointValue);
        Assert.Equal(1, report.Scale);
        var updates = report.GetValues().ToList();
        Assert.Equal(73.0, updates[0].Value);
        Assert.Equal(ThermostatSetpointCc.Setpoint(1), updates[0].Id);
        Assert.Equal("°F", updates[0].Metadata!.Unit);
        Assert.Equal("Setpoint (Heating)", updates[0].Metadata!.Label);
        Assert.Equal(1, CcTest.Values(report)[ThermostatSetpointCc.SetpointScale(1)]);
        Assert.Equal("4303010949", CcTest.Hex(new ThermostatSetpointReport(1, 73, 1)));

        // Type N/A: not supported, no float, no values.
        var na = CcTest.Parse<ThermostatSetpointReport>("430300");
        Assert.Equal(0, na.Type);
        Assert.Empty(na.GetValues());

        Assert.NotNull(CcTest.Parse<UnknownCommand>("430301").Reason);
    }

    [Fact]
    public void Supported_report_uses_interpretation_a()
    {
        Assert.Equal("4304", CcTest.Hex(new ThermostatSetpointSupportedGet()));
        // Bits 1, 2, 3 → Heating, Cooling, Furnace; bit 8 → Energy Save Cooling; bit 12 is reserved.
        var report = CcTest.Parse<ThermostatSetpointSupportedReport>("43050E11");
        Assert.Equal([1, 2, 7, 0x0C], report.SupportedSetpointTypes);
        Assert.Equal("43050E01", CcTest.Hex(report));
        Assert.Equal([1, 2, 7, 0x0C], (IReadOnlyList<int>)CcTest.Values(report)[ThermostatSetpointCc.SupportedSetpointTypes()]!);
        // Nothing supported is invalid.
        Assert.NotNull(CcTest.Parse<UnknownCommand>("430500").Reason);
        Assert.Throws<ArgumentException>(() => new ThermostatSetpointSupportedReport([]));
    }

    [Fact]
    public void Capabilities_get_and_report()
    {
        Assert.Equal("430901", CcTest.Hex(new ThermostatSetpointCapabilitiesGet(0x01)));
        var report = CcTest.Parse<ThermostatSetpointCapabilitiesReport>("430A010105011E");
        Assert.Equal(1, report.Type);
        Assert.Equal(5, report.MinValue);
        Assert.Equal(30, report.MaxValue);
        Assert.Equal(0, report.MinValueScale);
        var meta = report.SetpointMetadata();
        Assert.Equal(5, meta.Min);
        Assert.Equal(30, meta.Max);
        Assert.Equal("°C", meta.Unit);
        Assert.Equal("430A010105011E", CcTest.Hex(report));
        Assert.Equal(1, CcTest.Parse<ThermostatSetpointCapabilitiesGet>("430901").SetpointType);
    }

    [Fact]
    public async Task Interview_v1_probes_every_setpoint_type()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.ThermostatSetpoint, 2, get => get switch
        {
            ThermostatSetpointSupportedGet => "430506", // ignored for V1/V2
            ThermostatSetpointGet { SetpointType: 1 } => "4303010114",
            ThermostatSetpointGet { SetpointType: 0x0B } => "43030B0110",
            ThermostatSetpointGet => "430300", // N/A → does not match → no response
            _ => null,
        });
        var result = await ThermostatSetpointCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None);
        Assert.True(result.IsSuccess);
        var sent = ctx.SentHex();
        Assert.Equal("4304", sent[0]);
        Assert.Equal(16, sent.Count); // supported get + types 1..15
        Assert.Equal("43020F", sent[^1]);
        Assert.Equal([1, 0x0B], (IReadOnlyList<int>)ctx.Values[ThermostatSetpointCc.SupportedSetpointTypes()]!);
        Assert.Equal(20.0, ctx.Values[ThermostatSetpointCc.Setpoint(1)]);
        Assert.Equal(16.0, ctx.Values[ThermostatSetpointCc.Setpoint(0x0B)]);
    }

    [Fact]
    public async Task Interview_v3_uses_supported_types_and_capabilities()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.ThermostatSetpoint, 3, get => get switch
        {
            ThermostatSetpointSupportedGet => "430506",
            ThermostatSetpointCapabilitiesGet { SetpointType: 1 } => "430A010105011E",
            ThermostatSetpointGet g => $"43030{g.SetpointType}0114",
            _ => null,
        });
        var result = await ThermostatSetpointCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None);
        Assert.True(result.IsSuccess);
        Assert.Equal(["4304", "430901", "430902", "430201", "430202"], ctx.SentHex());
        Assert.Equal(30, ctx.Metadata[ThermostatSetpointCc.Setpoint(1)].Max);
        Assert.Equal(20.0, ctx.Values[ThermostatSetpointCc.Setpoint(2)]);
    }

    [Fact]
    public async Task Interview_v3_stops_without_supported_types()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.ThermostatSetpoint, 3, _ => null);
        Assert.True((await ThermostatSetpointCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsFailure);
        Assert.Equal(["4304"], ctx.SentHex());
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.ThermostatSetpoint)!;
        Assert.Equal(3, def.ImplementedVersion);
        var set = Assert.IsType<ThermostatSetpointSet>(def.SetValue!(ThermostatSetpointCc.Setpoint(2), 22.5, ValueSetOptions.None));
        Assert.Equal(2, set.SetpointType);
        Assert.Equal(0, set.Scale);
        var f = Assert.IsType<ThermostatSetpointSet>(def.SetValue(ThermostatSetpointCc.Setpoint(1), new ThermostatSetpointValue(70, 1), ValueSetOptions.None));
        Assert.Equal(1, f.Scale);
        Assert.Equal(70, f.SetpointValue);
        Assert.Throws<ArgumentException>(() => def.SetValue(new ValueId(CommandClasses.ThermostatSetpoint, 0, "setpoint"), 20, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(ThermostatSetpointCc.Setpoint(1), "20", ValueSetOptions.None));
        Assert.Null(def.SetValue(ThermostatSetpointCc.SetpointScale(1), 1, ValueSetOptions.None));
        var poll = Assert.IsType<ThermostatSetpointGet>(def.PollValue!(ThermostatSetpointCc.Setpoint(0x0B)));
        Assert.Equal(0x0B, poll.SetpointType);
        Assert.Null(def.PollValue(ThermostatSetpointCc.SupportedSetpointTypes()));
    }

    [Fact]
    public void Set_value_uses_the_scale_the_device_reported()
    {
        var stored = new ValueSetOptions { StoredValues = new Dictionary<ValueId, object?> { [ThermostatSetpointCc.SetpointScale(1)] = 1 } };
        var def = ThermostatSetpointCc.Definition;
        Assert.Equal("4301010946", CcTest.Hex(def.SetValue!(ThermostatSetpointCc.Setpoint(1), 70, stored)!));
        // Another type has no known scale: Celsius.
        Assert.Equal("4301020114", CcTest.Hex(def.SetValue(ThermostatSetpointCc.Setpoint(2), 20, stored)!));
        // An explicit scale wins.
        Assert.Equal("4301010114", CcTest.Hex(def.SetValue(ThermostatSetpointCc.Setpoint(1), new ThermostatSetpointValue(20, 0), stored)!));
    }

    [Fact]
    public async Task Reports_keep_the_range_and_update_the_unit()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.ThermostatSetpoint, 3, get => get switch
        {
            ThermostatSetpointSupportedGet => "430502",
            ThermostatSetpointCapabilitiesGet => "430A010105011E",
            _ => "4303010114",
        });
        Assert.True((await ThermostatSetpointCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        var meta = ctx.Metadata[ThermostatSetpointCc.Setpoint(1)];
        Assert.Equal((5.0, 30.0, "°C"), (meta.Min, meta.Max, meta.Unit));

        ctx.Store(CcTest.Parse<ThermostatSetpointReport>("4303010949"));
        meta = ctx.Metadata[ThermostatSetpointCc.Setpoint(1)];
        Assert.Equal((5.0, 30.0, "°F"), (meta.Min, meta.Max, meta.Unit));
    }
}
