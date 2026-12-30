using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class MeterCcTests
{
    private static CcDefinition Def => CcRegistry.Get(CommandClasses.Meter)!;

    [Theory]
    [InlineData(1, null, "3201")]
    [InlineData(2, 0x03, "320118")]
    [InlineData(3, 0x06, "320130")]
    [InlineData(4, 0x0F, "32013801")]
    [InlineData(1, 0x03, "3201")]
    public void Get_serializes_by_version(byte version, int? scale, string expected) =>
        Assert.Equal(expected, CcTest.Hex(new MeterGet(scale), version));

    [Fact]
    public void Get_with_rate_type_from_version_4()
    {
        Assert.Equal("320148", CcTest.Hex(new MeterGet(1, MeterRateType.Consumed), version: 4));
        Assert.Equal("320108", CcTest.Hex(new MeterGet(1, MeterRateType.Consumed), version: 3));
        var parsed = CcTest.Parse<MeterGet>("32013801");
        Assert.Equal(8, parsed.Scale);
        Assert.Null(CcTest.Parse<MeterGet>("3201").Scale);
    }

    [Fact]
    public void SupportedGet_and_Reset_serialize()
    {
        Assert.Equal("3203", CcTest.Hex(new MeterSupportedGet()));
        Assert.Equal("3205", CcTest.Hex(new MeterReset()));
        // zwave-js vector: type 7, scale 3, unspecified, 12.3.
        Assert.Equal("320507397B", CcTest.Hex(new MeterReset(new MeterResetTarget(7, 3, MeterRateType.Unspecified, 12.3))));
        var parsed = CcTest.Parse<MeterReset>("320507397B");
        Assert.Equal(new MeterResetTarget(7, 3, MeterRateType.Unspecified, 12.3), parsed.Target);
        Assert.Null(CcTest.Parse<MeterReset>("3205").Target);
    }

    [Fact]
    public void Report_v1()
    {
        var cc = CcTest.Parse<MeterReport>("3202033137");
        Assert.Equal(3, cc.MeterType);
        Assert.Equal(2, cc.Scale);
        Assert.Equal(5.5, cc.Reading);
        Assert.Equal(MeterRateType.Unspecified, cc.RateType);
        Assert.Equal((ushort)0, cc.DeltaTime);
        Assert.Null(cc.PreviousValue);
        var value = Assert.Single(cc.GetValues());
        Assert.Equal(MeterCc.MeterValue(3, MeterRateType.Unspecified, 2), value.Id);
        Assert.Equal("197120", value.Id.PropertyKey);
        Assert.Equal("Water [US gallons]", value.Metadata!.Label);
        Assert.Equal("gal", value.Metadata.Unit);
    }

    [Fact]
    public void Report_v2_with_and_without_time_delta()
    {
        var noDelta = CcTest.Parse<MeterReport>("32024331370000", version: 2);
        Assert.Equal(MeterRateType.Produced, noDelta.RateType);
        Assert.Equal((ushort)0, noDelta.DeltaTime);
        Assert.Null(noDelta.PreviousValue);
        Assert.Equal("Water Production [US gallons]", Assert.Single(noDelta.GetValues()).Metadata!.Label);

        var delta = CcTest.Parse<MeterReport>("3202433137000536", version: 2);
        Assert.Equal((ushort)5, delta.DeltaTime);
        Assert.Equal(5.4, delta.PreviousValue);

        Assert.Null(CcTest.Parse<MeterReport>("3202433137FFFF36", version: 2).DeltaTime);

        // Before version 2 the rate type is not used for the value ID.
        var asV1 = CcTest.Parse<MeterReport>("32024331370000", version: 1);
        Assert.Equal(MeterCc.MeterValue(3, MeterRateType.Unspecified, 2), Assert.Single(asV1.GetValues()).Id);
    }

    [Fact]
    public void Report_serializes_the_previous_value_with_the_shared_precision_and_size()
    {
        var cc = new MeterReport(3, 2, 5, MeterRateType.Produced, 5, 1234.5);
        Assert.Equal("32024332003200053039", CcTest.Hex(cc));
        var parsed = CcTest.Parse<MeterReport>(CcTest.Hex(cc));
        Assert.Equal(5, parsed.Reading);
        Assert.Equal(1234.5, parsed.PreviousValue);
    }

    [Fact]
    public void Report_rounds_or_shares_precision_when_needed()
    {
        var rounded = CcTest.Parse<MeterReport>(CcTest.Hex(new MeterReport(3, 2, 21474836.5, MeterRateType.Produced, 5, 0.01)));
        Assert.Equal(21474836.5, rounded.Reading);
        Assert.Equal(0, rounded.PreviousValue);
        var shared = CcTest.Parse<MeterReport>(CcTest.Hex(new MeterReport(3, 2, 21474836.5, MeterRateType.Produced, 5, 21474836.48)));
        Assert.Equal(21474836.5, shared.PreviousValue);
    }

    [Fact]
    public void Report_v3_and_v4_scales()
    {
        Assert.Equal(6, CcTest.Parse<MeterReport>("3202C13137000536").Scale);
        var v4 = CcTest.Parse<MeterReport>("3202C1393700053601", version: 6);
        Assert.Equal(8, v4.Scale);
        Assert.Equal(MeterCc.MeterValue(1, MeterRateType.Produced, 8), Assert.Single(v4.GetValues()).Id);
        Assert.Equal("Electric Production [kVarh]", v4.GetValues().Single().Metadata!.Label);
        // Before version 3 only the lower 2 bits of the scale count.
        Assert.Equal(MeterCc.MeterValue(1, MeterRateType.Produced, 0), Assert.Single(CcTest.Parse<MeterReport>("3202C1393700053601", version: 2).GetValues()).Id);
        Assert.Equal("3202C1393700053601", CcTest.Hex(new MeterReport(1, 8, 5.5, MeterRateType.Produced, 5, 5.4)));
    }

    [Fact]
    public void Report_validation_drops_unknown_meters_and_scales()
    {
        Assert.Empty(CcTest.Parse<MeterReport>("3202DF393700053601", version: 6).GetValues()); // meter type 31
        Assert.Empty(CcTest.Parse<MeterReport>("3202C4393700053601", version: 6).GetValues()); // cooling, scale 8

        var report = CcTest.Parse<MeterReport>("3202213137", version: 4); // electric consumed W
        var stored = new Dictionary<ValueId, object?>
        {
            [MeterCc.TypeValue()] = 1,
            [MeterCc.SupportedScales()] = new[] { 0, 2 },
            [MeterCc.SupportedRateTypes()] = new[] { 1 },
        };
        Assert.Single(report.GetValues(id => stored.GetValueOrDefault(id)));
        stored[MeterCc.SupportedRateTypes()] = new[] { 2 };
        Assert.Empty(report.GetValues(id => stored.GetValueOrDefault(id)));
        stored[MeterCc.SupportedRateTypes()] = null;
        stored[MeterCc.TypeValue()] = 3;
        Assert.Empty(report.GetValues(id => stored.GetValueOrDefault(id)));
    }

    [Fact]
    public void SupportedReport_v2_and_v4()
    {
        var v2 = CcTest.Parse<MeterSupportedReport>("3204956E");
        Assert.Equal(21, v2.MeterType);
        Assert.True(v2.SupportsReset);
        Assert.Empty(v2.SupportedRateTypes);
        Assert.Equal([1, 2, 3, 5, 6], v2.SupportedScales);

        var v4 = CcTest.Parse<MeterSupportedReport>("3204D581020101");
        Assert.Equal([MeterRateType.Produced], v4.SupportedRateTypes);
        Assert.Equal([0, 7, 15], v4.SupportedScales);
        Assert.Equal("3204D581020101", CcTest.Hex(v4));
        Assert.Equal("3204956E", CcTest.Hex(v2));

        var values = CcTest.Values(v4);
        Assert.Equal(21, values[MeterCc.TypeValue()]);
        Assert.Equal(true, values[MeterCc.SupportsReset()]);
        Assert.Equal([2], (IReadOnlyList<int>)values[MeterCc.SupportedRateTypes()]!);
    }

    [Fact]
    public void Get_matches_scale_and_rate_type()
    {
        var get = new MeterGet(2, MeterRateType.Consumed);
        Assert.True(get.IsExpectedReport(new MeterReport(1, 2, 1, MeterRateType.Consumed)));
        Assert.False(get.IsExpectedReport(new MeterReport(1, 0, 1, MeterRateType.Consumed)));
        Assert.False(get.IsExpectedReport(new MeterReport(1, 2, 1, MeterRateType.Produced)));
        Assert.True(new MeterGet().IsExpectedReport(new MeterReport(1, 2, 1)));
    }

    [Fact]
    public void Set_value_resets()
    {
        Assert.Null(Assert.IsType<MeterReset>(Def.SetValue!(MeterCc.ResetAll(), true, ValueSetOptions.None)).Target);
        var single = Assert.IsType<MeterReset>(Def.SetValue(MeterCc.ResetSingle(1, MeterRateType.Consumed, 0), true, ValueSetOptions.None));
        Assert.Equal(new MeterResetTarget(1, 0, MeterRateType.Consumed, 0), single.Target);
        Assert.Equal("3205210100", CcTest.Hex(single));
        Assert.Throws<ArgumentException>(() => Def.SetValue(MeterCc.ResetAll(), false, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => Def.SetValue(MeterCc.ResetAll() with { PropertyKey = "x" }, true, ValueSetOptions.None));
        Assert.Null(Def.SetValue(MeterCc.MeterValue(1, MeterRateType.Consumed, 0), true, ValueSetOptions.None));
    }

    [Fact]
    public void Poll_value_uses_the_property_key()
    {
        var get = Assert.IsType<MeterGet>(Def.PollValue!(MeterCc.MeterValue(1, MeterRateType.Produced, 2)));
        Assert.Equal(2, get.Scale);
        Assert.Equal(MeterRateType.Produced, get.RateType);
        Assert.Throws<ArgumentException>(() => Def.PollValue(new ValueId(CommandClasses.Meter, 0, "value")));
        Assert.Null(Def.PollValue(MeterCc.TypeValue()));
        Assert.Equal((0x05, MeterRateType.Produced, 0x09), MeterCc.SplitPropertyKey(329986));
    }

    [Fact]
    public void Interview_v6_creates_reset_metadata_and_queries_all_values()
    {
        var ctx = new Group1InterviewContext(CommandClasses.Meter, 6, cmd => cmd switch
        {
            MeterSupportedGet => new MeterSupportedReport(1, true, [0, 2], [MeterRateType.Consumed, MeterRateType.Produced]),
            MeterGet g => new MeterReport(1, g.Scale!.Value, 1.5, g.RateType!.Value),
            _ => null,
        });
        Assert.True(ctx.Interview().IsSuccess);
        Assert.Equal(4, ctx.Sent.OfType<MeterGet>().Count());
        Assert.Equal("Reset Electric Consumption [kWh]", ctx.Metadata[MeterCc.ResetSingle(1, MeterRateType.Consumed, 0)].Label);
        Assert.False(ctx.Metadata.ContainsKey(MeterCc.ResetSingle(1, MeterRateType.Consumed, 2))); // W is not accumulated
        Assert.Equal(1.5, ctx.Values[MeterCc.MeterValue(1, MeterRateType.Produced, 2)]);

        var v3 = new Group1InterviewContext(CommandClasses.Meter, 3, cmd => cmd switch
        {
            MeterSupportedGet => new MeterSupportedReport(1, true, [0], []),
            MeterGet => new MeterReport(1, 0, 1),
            _ => null,
        });
        Assert.True(v3.Interview().IsSuccess);
        Assert.Equal("Reset accumulated values", v3.Metadata[MeterCc.ResetAll()].Label);
        Assert.Single(v3.Sent.OfType<MeterGet>());
    }

    [Fact]
    public void A_reset_sets_the_accumulated_readings_to_zero()
    {
        var kWh = MeterCc.MeterValue(1, MeterRateType.Consumed, 0, 1);
        var stored = new Dictionary<ValueId, object?>
        {
            [kWh] = 12.5,
            [MeterCc.MeterValue(1, MeterRateType.Consumed, 2, 1)] = 100.0, // W: not accumulated
            [MeterCc.MeterValue(1, MeterRateType.Consumed, 0, 2)] = 3.0, // another endpoint
        };
        Assert.Equal([new ValueUpdate(kWh, 0d)], MeterCc.ValuesAfterReset(MeterCc.ResetAll(1), stored));
        Assert.Equal([new ValueUpdate(kWh, 0d)], MeterCc.ValuesAfterReset(MeterCc.ResetSingle(1, MeterRateType.Consumed, 0, 1), stored));
        Assert.Empty(MeterCc.ValuesAfterReset(MeterCc.ResetSingle(1, MeterRateType.Consumed, 2, 1), stored));
        Assert.Empty(MeterCc.ValuesAfterReset(kWh, stored));
    }
}
