using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class MultilevelSensorCcTests
{
    private static CcDefinition Def => CcRegistry.Get(CommandClasses.MultilevelSensor)!;

    [Fact]
    public void Get_serializes_with_and_without_type()
    {
        Assert.Equal("3104", CcTest.Hex(new MultilevelSensorGet()));
        Assert.Equal("31040108", CcTest.Hex(new MultilevelSensorGet(0x01, 1)));
        var parsed = CcTest.Parse<MultilevelSensorGet>("31040508");
        Assert.Equal((byte)0x05, parsed.SensorType);
        Assert.Equal((byte)1, parsed.Scale);
        Assert.Null(CcTest.Parse<MultilevelSensorGet>("3104").SensorType);
    }

    [Fact]
    public void Report_parses_the_value_and_reports_it_under_the_sensor_name()
    {
        var report = CcTest.Parse<MultilevelSensorReport>("3105012200FA");
        Assert.Equal(0x01, report.SensorType);
        Assert.Equal(0, report.Scale);
        Assert.Equal(25.0, report.Reading);
        var value = Assert.Single(report.GetValues());
        Assert.Equal(new ValueId(CommandClasses.MultilevelSensor, 0, "Air temperature"), value.Id);
        Assert.Equal(25.0, value.Value);
        Assert.Equal("°C", value.Metadata!.Unit);
        Assert.Equal("Air temperature", value.Metadata.Label);
        Assert.Equal("Celsius", report.ScaleInfo.Label);

        Assert.Equal("3105012200FF", CcTest.Hex(new MultilevelSensorReport(0x01, 0, 25.5)));
        Assert.Equal(-1.5, CcTest.Parse<MultilevelSensorReport>("31050121F1").Reading);
    }

    [Fact]
    public void Unknown_types_are_dropped_before_version_5()
    {
        var v4 = CcTest.Parse<MultilevelSensorReport>("31057F0105", version: 4);
        Assert.False(v4.IsKnownMeasurement);
        Assert.Empty(v4.GetValues());
        var v4UnknownScale = CcTest.Parse<MultilevelSensorReport>("3105011905", version: 4); // air temperature, scale 3
        Assert.Empty(v4UnknownScale.GetValues());

        var v11 = CcTest.Parse<MultilevelSensorReport>("31057F0105", version: 11);
        Assert.Equal("UNKNOWN (0x7f)", Assert.Single(v11.GetValues()).Id.Property);
    }

    [Fact]
    public void Version_5_validation_uses_the_stored_supported_lists()
    {
        var report = CcTest.Parse<MultilevelSensorReport>("3105050901", version: 5); // humidity, scale 1
        var stored = new Dictionary<ValueId, object?>
        {
            [MultilevelSensorCc.SupportedSensorTypes()] = new[] { 1, 5 },
            [MultilevelSensorCc.SupportedScales(5)] = new[] { 0 },
        };
        Assert.Empty(report.GetValues(id => stored.GetValueOrDefault(id)));
        stored[MultilevelSensorCc.SupportedScales(5)] = new[] { 0, 1 };
        Assert.Equal("g/m³", Assert.Single(report.GetValues(id => stored.GetValueOrDefault(id))).Metadata!.Unit);
        stored[MultilevelSensorCc.SupportedSensorTypes()] = new[] { 1 };
        Assert.Empty(report.GetValues(id => stored.GetValueOrDefault(id)));
    }

    [Fact]
    public void Supported_sensor_and_scale_reports()
    {
        var sensors = CcTest.Parse<MultilevelSensorSupportedSensorReport>("310205");
        Assert.Equal([1, 3], sensors.SupportedSensorTypes);
        Assert.Equal(sensors.SupportedSensorTypes, CcTest.Values(sensors)[MultilevelSensorCc.SupportedSensorTypes()]);
        Assert.Equal("310205", CcTest.Hex(sensors));
        Assert.Equal("3101", CcTest.Hex(new MultilevelSensorGetSupportedSensor()));

        Assert.Equal("310301", CcTest.Hex(new MultilevelSensorGetSupportedScale(0x01)));
        Assert.Equal((byte)0x01, CcTest.Parse<MultilevelSensorGetSupportedScale>("310301").SensorType);
        var scales = CcTest.Parse<MultilevelSensorSupportedScaleReport>("310601F3");
        Assert.Equal(0x01, scales.SensorType);
        Assert.Equal([0, 1], scales.SupportedScales);
        Assert.Equal(scales.SupportedScales, CcTest.Values(scales)[MultilevelSensorCc.SupportedScales(1)]);
        Assert.Equal("1", MultilevelSensorCc.SupportedScales(1).PropertyKey);
        Assert.Equal("31060103", CcTest.Hex(scales));
    }

    [Fact]
    public void Get_matches_the_requested_type()
    {
        var get = new MultilevelSensorGet(0x01, 0);
        Assert.True(get.IsExpectedReport(new MultilevelSensorReport(0x01, 1, 2)));
        Assert.False(get.IsExpectedReport(new MultilevelSensorReport(0x05, 0, 2)));
        Assert.True(new MultilevelSensorGet().IsExpectedReport(new MultilevelSensorReport(0x05, 0, 2)));
    }

    [Fact]
    public void Poll_by_sensor_name()
    {
        var get = Assert.IsType<MultilevelSensorGet>(Def.PollValue!(MultilevelSensorCc.SensorValue(0x05)));
        Assert.Equal((byte)0x05, get.SensorType);
        Assert.Equal((byte)0x7F, Assert.IsType<MultilevelSensorGet>(Def.PollValue(MultilevelSensorCc.SensorValue(0x7F))).SensorType);
        Assert.Null(Def.PollValue(MultilevelSensorCc.SupportedScales(5)));
        Assert.Null(Def.PollValue(MultilevelSensorCc.SupportedSensorTypes()));
        Assert.Null(Def.SetValue);
    }

    [Fact]
    public void Scale_tables_are_ported()
    {
        Assert.Equal(88, MultilevelSensorTypes.All.Count);
        Assert.Equal("temperature", MultilevelSensorTypes.Get(0x0B)!.ScaleGroupName);
        Assert.Equal("Fahrenheit", MultilevelSensorTypes.GetScale(0x0B, 1)!.Label);
        Assert.Equal("Person counter (exiting)", MultilevelSensorTypes.GetName(0x58));
        Assert.Equal("Unknown (0x07)", SensorScale.Unknown(7).Label);
    }

    [Fact]
    public void Interview_v5_queries_types_scales_and_values()
    {
        var ctx = new Group1InterviewContext(CommandClasses.MultilevelSensor, 11, cmd => cmd switch
        {
            MultilevelSensorGetSupportedSensor => CcTest.Parse<MultilevelSensorSupportedSensorReport>("310211"), // 1 and 5
            MultilevelSensorGetSupportedScale { SensorType: 1 } => CcTest.Parse<MultilevelSensorSupportedScaleReport>("31060102"), // F only
            MultilevelSensorGetSupportedScale { SensorType: 5 } => CcTest.Parse<MultilevelSensorSupportedScaleReport>("31060501"),
            MultilevelSensorGet { SensorType: 1, Scale: 1 } => CcTest.Parse<MultilevelSensorReport>("3105010A0048", version: 11),
            MultilevelSensorGet { SensorType: 5, Scale: 0 } => CcTest.Parse<MultilevelSensorReport>("310505012D", version: 11),
            _ => null,
        });
        Assert.True(ctx.Interview().IsSuccess);
        Assert.Equal(72.0, ctx.Values[MultilevelSensorCc.SensorValue(1)]);
        Assert.Equal(45.0, ctx.Values[MultilevelSensorCc.SensorValue(5)]);
        Assert.Equal([1, 5], (IReadOnlyList<int>)ctx.Values[MultilevelSensorCc.SupportedSensorTypes()]!);
    }
}
