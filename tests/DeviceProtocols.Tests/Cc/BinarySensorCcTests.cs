using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class BinarySensorCcTests
{
    private static CcDefinition Def => CcRegistry.Get(CommandClasses.BinarySensor)!;

    [Fact]
    public void Get_serializes_with_and_without_type()
    {
        Assert.Equal("3002FF", CcTest.Hex(new BinarySensorGet()));
        Assert.Equal("300203", CcTest.Hex(new BinarySensorGet(0x03)));
        Assert.Equal("3001", CcTest.Hex(new BinarySensorSupportedGet()));
        Assert.Equal((byte)0x03, CcTest.Parse<BinarySensorGet>("300203").SensorType);
    }

    [Fact]
    public void Report_v1_is_stored_under_Any()
    {
        var report = CcTest.Parse<BinarySensorReport>("3003FF");
        Assert.True(report.State);
        Assert.Equal(BinarySensorCc.AnyType, report.SensorType);
        var value = Assert.Single(report.GetValues());
        Assert.Equal(new ValueId(CommandClasses.BinarySensor, 0, "Any"), value.Id);
        Assert.Equal("Sensor state (Any)", value.Metadata!.Label);
    }

    [Fact]
    public void Report_v2_uses_the_sensor_type_only_from_version_2()
    {
        var v2 = CcTest.Parse<BinarySensorReport>("30030004", version: 2);
        Assert.False(v2.State);
        Assert.Equal(0x04, v2.SensorType);
        Assert.Equal(false, CcTest.Values(v2)[BinarySensorCc.State(0x04)]);
        Assert.Equal("CO2", BinarySensorCc.State(0x04).Property);

        // A version 1 node's type byte is ignored, like zwave-js does.
        var v1 = CcTest.Parse<BinarySensorReport>("30030004", version: 1);
        Assert.Equal(BinarySensorCc.State(BinarySensorCc.AnyType), Assert.Single(v1.GetValues()).Id);

        Assert.Equal("3003FF0C", CcTest.Hex(new BinarySensorReport(true, 0x0C)));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("30030020").Reason); // unknown sensor type
    }

    [Fact]
    public void Report_for_any_uses_the_first_supported_type()
    {
        var report = CcTest.Parse<BinarySensorReport>("3003FF", version: 2);
        var stored = new Dictionary<ValueId, object?> { [BinarySensorCc.SupportedSensorTypes()] = new[] { 0x0C, 0x08 } };
        var value = Assert.Single(report.GetValues(id => stored.GetValueOrDefault(id)));
        Assert.Equal("Motion", value.Id.Property);
    }

    [Fact]
    public void SupportedReport_parses_the_bitmask()
    {
        // zwave-js vector.
        var report = CcTest.Parse<BinarySensorSupportedReport>("3004AA02");
        Assert.Equal([1, 3, 5, 7, 9], report.SupportedSensorTypes);
        Assert.Equal(report.SupportedSensorTypes, CcTest.Values(report)[BinarySensorCc.SupportedSensorTypes()]);
        Assert.Equal("3004AA02", CcTest.Hex(report));
    }

    [Fact]
    public void Get_matches_the_requested_type_or_any()
    {
        var get = new BinarySensorGet(0x0C);
        Assert.True(get.IsExpectedReport(new BinarySensorReport(true, 0x0C)));
        Assert.True(get.IsExpectedReport(new BinarySensorReport(true)));
        Assert.False(get.IsExpectedReport(new BinarySensorReport(true, 0x08)));
        Assert.True(new BinarySensorGet().IsExpectedReport(new BinarySensorReport(true, 0x08)));
    }

    [Fact]
    public void Poll_and_basic_mapping()
    {
        Assert.Equal((byte)0x0A, Assert.IsType<BinarySensorGet>(Def.PollValue!(BinarySensorCc.State(0x0A))).SensorType);
        Assert.Null(Def.PollValue(BinarySensorCc.SupportedSensorTypes()));
        Assert.Null(Def.SetValue);
        var mapped = Assert.Single(Def.MapBasicValue!(0, 0xFF));
        Assert.Equal(BinarySensorCc.State(BinarySensorCc.AnyType), mapped.Id);
        Assert.Equal(true, mapped.Value);
    }

    [Fact]
    public void Interview_v2_queries_each_supported_type()
    {
        var ctx = new Group1InterviewContext(CommandClasses.BinarySensor, 2, cmd => cmd switch
        {
            BinarySensorSupportedGet => CcTest.Parse<BinarySensorSupportedReport>("30040011"), // 12 Motion, 8 Tamper
            BinarySensorGet g => new BinarySensorReport(g.SensorType == 0x0C, g.SensorType!.Value),
            _ => null,
        });
        Assert.True(ctx.Interview().IsSuccess);
        Assert.Equal(true, ctx.Values[BinarySensorCc.State(0x0C)]);
        Assert.Equal(false, ctx.Values[BinarySensorCc.State(0x08)]);

        var timeout = new Group1InterviewContext(CommandClasses.BinarySensor, 2, _ => null);
        Assert.True(timeout.Interview().IsFailure);
    }

    [Fact]
    public void Basic_values_map_to_a_sensor_type_the_endpoint_has()
    {
        Assert.Equal(BinarySensorCc.State(0xFF, 1), BinarySensorCc.MapBasic(1, 255, _ => false).Id);
        HashSet<ValueId> known = [BinarySensorCc.State(0x0C, 1), BinarySensorCc.State(0x08, 1)];
        var mapped = BinarySensorCc.MapBasic(1, 255, known.Contains);
        Assert.Equal(BinarySensorCc.State(0x08, 1), mapped.Id); // the lowest type
        Assert.Equal(true, mapped.Value);
        known.Add(BinarySensorCc.State(0xFF, 1));
        Assert.Equal(BinarySensorCc.State(0xFF, 1), BinarySensorCc.MapBasic(1, 0, known.Contains).Id);
    }
}
