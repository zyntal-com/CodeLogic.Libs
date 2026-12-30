using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Vectors from zwave-js packages/zwave-js/src/lib/test/cc/HumidityControlSetpointCC.test.ts.
public class HumidityControlSetpointCcTests
{
    [Fact]
    public void Get_and_set_serialize()
    {
        var get = new HumidityControlSetpointGet(1);
        Assert.Equal("640201", CcTest.Hex(get));
        // encodeFloatWithScale(57, 1) = 09 39
        Assert.Equal("6401010939", CcTest.Hex(new HumidityControlSetpointSet(1, 57, 1)));
        var set = CcTest.Parse<HumidityControlSetpointSet>("6401010939");
        Assert.Equal(57, set.SetpointValue);
        Assert.Equal(1, set.Scale);
        Assert.True(get.IsExpectedReport(CcTest.Parse<HumidityControlSetpointReport>("640301090C")));
        Assert.False(get.IsExpectedReport(CcTest.Parse<HumidityControlSetpointReport>("640302090C")));
    }

    [Fact]
    public void Report_sets_value_scale_and_unit()
    {
        var report = CcTest.Parse<HumidityControlSetpointReport>("640301090C");
        Assert.Equal(1, report.Type);
        Assert.Equal(1, report.Scale);
        Assert.Equal(12, report.SetpointValue);
        var values = CcTest.Values(report);
        Assert.Equal(12.0, values[HumidityControlSetpointCc.Setpoint(1)]);
        Assert.Equal(1, values[HumidityControlSetpointCc.SetpointScale(1)]);
        var meta = report.GetValues().First().Metadata!;
        Assert.Equal("g/m³", meta.Unit);
        Assert.Equal("Setpoint (Humidifier)", meta.Label);
        Assert.Equal("640301090C", CcTest.Hex(report));
        Assert.Empty(CcTest.Parse<HumidityControlSetpointReport>("640300").GetValues());
    }

    [Fact]
    public void Supported_get_and_report()
    {
        Assert.Equal("6404", CcTest.Hex(new HumidityControlSetpointSupportedGet()));
        var report = CcTest.Parse<HumidityControlSetpointSupportedReport>("64050A");
        Assert.Equal([1, 3], report.SupportedSetpointTypes);
        Assert.Equal([1, 3], (IReadOnlyList<int>)CcTest.Values(report)[HumidityControlSetpointCc.SupportedSetpointTypes()]!);
        Assert.Equal("64050A", CcTest.Hex(report));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("6405").Reason);
    }

    [Fact]
    public void Scale_supported_get_and_report()
    {
        Assert.Equal("640603", CcTest.Hex(new HumidityControlSetpointScaleSupportedGet(3)));
        var report = CcTest.Parse<HumidityControlSetpointScaleSupportedReport>("640703");
        Assert.Equal([0, 1], report.SupportedScales);
        Assert.Equal([1], CcTest.Parse<HumidityControlSetpointScaleSupportedReport>("6407F2").SupportedScales);
        Assert.Equal("640703", CcTest.Hex(report));
        var meta = HumidityControlSetpointCc.SetpointScaleMetadata(1, report.SupportedScales);
        Assert.Equal("%", meta.States![0]);
        Assert.Equal("g/m³", meta.States[1]);
    }

    [Fact]
    public void Capabilities_get_and_report()
    {
        Assert.Equal("640803", CcTest.Hex(new HumidityControlSetpointCapabilitiesGet(3)));
        var report = CcTest.Parse<HumidityControlSetpointCapabilitiesReport>("640901090A095A");
        Assert.Equal(1, report.Type);
        Assert.Equal(10, report.MinValue);
        Assert.Equal(1, report.MinValueScale);
        Assert.Equal(90, report.MaxValue);
        Assert.Equal(1, report.MaxValueScale);
        var meta = report.SetpointMetadata();
        Assert.Equal(10, meta.Min);
        Assert.Equal(90, meta.Max);
        Assert.Equal("g/m³", meta.Unit);
        Assert.Equal("640901090A095A", CcTest.Hex(report));
    }

    [Fact]
    public async Task Interview_queries_scales_capabilities_and_values()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.HumidityControlSetpoint, 2, get => get switch
        {
            HumidityControlSetpointSupportedGet => "640502",
            HumidityControlSetpointScaleSupportedGet => "640701",
            HumidityControlSetpointCapabilitiesGet => "6409010114015A",
            HumidityControlSetpointGet => "6403010132",
            _ => null,
        });
        Assert.True((await HumidityControlSetpointCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal(["6404", "640601", "640801", "640201"], ctx.SentHex());
        Assert.Equal("%", ctx.Metadata[HumidityControlSetpointCc.SetpointScale(1)].States![0]);
        Assert.Equal(90, ctx.Metadata[HumidityControlSetpointCc.Setpoint(1)].Max);
        Assert.Equal(50.0, ctx.Values[HumidityControlSetpointCc.Setpoint(1)]);

        var none = new Sg2InterviewContext(CommandClasses.HumidityControlSetpoint, 2, _ => null);
        Assert.True((await HumidityControlSetpointCc.Definition.Interviewer!.InterviewAsync(none, CancellationToken.None)).IsFailure);
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.HumidityControlSetpoint)!;
        Assert.Equal(2, def.ImplementedVersion);
        var set = Assert.IsType<HumidityControlSetpointSet>(def.SetValue!(HumidityControlSetpointCc.Setpoint(1), 45, ValueSetOptions.None));
        Assert.Equal(0, set.Scale);
        Assert.Equal(1, Assert.IsType<HumidityControlSetpointSet>(
            def.SetValue(HumidityControlSetpointCc.Setpoint(1), new HumidityControlSetpointValue(9, 1), ValueSetOptions.None)).Scale);
        Assert.Throws<ArgumentException>(() => def.SetValue(new ValueId(CommandClasses.HumidityControlSetpoint, 0, "setpoint"), 45, ValueSetOptions.None));
        Assert.Null(def.SetValue(HumidityControlSetpointCc.SetpointScale(1), 1, ValueSetOptions.None));
        Assert.Equal(3, Assert.IsType<HumidityControlSetpointGet>(def.PollValue!(HumidityControlSetpointCc.Setpoint(3))).SetpointType);
        Assert.Null(def.PollValue(HumidityControlSetpointCc.SetpointScale(1)));
    }

    [Fact]
    public void Set_value_uses_the_scale_the_device_reported()
    {
        var stored = new ValueSetOptions { StoredValues = new Dictionary<ValueId, object?> { [HumidityControlSetpointCc.SetpointScale(1)] = 1 } };
        Assert.Equal("640101090C", CcTest.Hex(HumidityControlSetpointCc.Definition.SetValue!(HumidityControlSetpointCc.Setpoint(1), 12, stored)!));
    }

    [Fact]
    public async Task Reports_keep_the_range_and_the_scale_states()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.HumidityControlSetpoint, 2, get => get switch
        {
            HumidityControlSetpointSupportedGet => "640502",
            HumidityControlSetpointScaleSupportedGet => "640703",
            HumidityControlSetpointCapabilitiesGet => "640901010A015A",
            _ => "6403010132",
        });
        Assert.True((await HumidityControlSetpointCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        ctx.Store(CcTest.Parse<HumidityControlSetpointReport>("640301090C"));
        var meta = ctx.Metadata[HumidityControlSetpointCc.Setpoint(1)];
        Assert.Equal((10.0, 90.0, "g/m³"), (meta.Min, meta.Max, meta.Unit));
        Assert.Equal([0L, 1L], ctx.Metadata[HumidityControlSetpointCc.SetpointScale(1)].States!.Keys);
    }
}
