using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class IndicatorCcTests
{
    private static CcDefinition Def => CcRegistry.Get(CommandClasses.Indicator)!;

    [Fact]
    public void Get_and_Set_serialize()
    {
        // zwave-js vectors.
        Assert.Equal("8702", CcTest.Hex(new IndicatorGet()));
        Assert.Equal("870205", CcTest.Hex(new IndicatorGet(5)));
        Assert.Equal("870117", CcTest.Hex(new IndicatorSet(23)));
        Assert.Equal("87010002010203050301", CcTest.Hex(new IndicatorSet([new IndicatorObject(1, 2, 3), new IndicatorObject(5, 3, 1)])));
        Assert.Equal("87010001300200", CcTest.Hex(new IndicatorSet([new IndicatorObject(0x30, 2, false)])));
        var parsed = CcTest.Parse<IndicatorSet>("87010002010203050301");
        Assert.Equal(2, parsed.Values!.Count);
        Assert.Equal((byte)23, CcTest.Parse<IndicatorSet>("870117").Indicator0Value);
    }

    [Fact]
    public void Report_v1_value()
    {
        var report = CcTest.Parse<IndicatorReport>("870337");
        Assert.Equal((byte)55, report.Indicator0Value);
        Assert.Null(report.Values);
        var value = Assert.Single(report.GetValues());
        Assert.Equal(IndicatorCc.ValueV1(), value.Id);
        Assert.Equal(55, value.Value);
        Assert.Equal("Indicator value", value.Metadata!.Label);
    }

    [Fact]
    public void Report_v1_value_is_ignored_when_the_node_has_v2_indicators()
    {
        var report = CcTest.Parse<IndicatorReport>("870337", version: 2);
        var stored = new Dictionary<ValueId, object?>
        {
            [IndicatorCc.SupportedIndicatorIds()] = new[] { 0x30 },
            [IndicatorCc.SupportedPropertyIds(0x30)] = new[] { 1 },
        };
        Assert.Empty(report.GetValues(id => stored.GetValueOrDefault(id)));
    }

    [Fact]
    public void Report_v2_exposes_binary_multilevel_and_sound_level()
    {
        var report = CcTest.Parse<IndicatorReport>("87030002010203050301", version: 4);
        Assert.Null(report.Indicator0Value);
        Assert.Equal(2, report.Values!.Count);
        var value = Assert.Single(report.GetValues()); // property 3 (on/off period) is not exposed
        Assert.Equal(new ValueId(CommandClasses.Indicator, 0, "1", "2"), value.Id);
        Assert.Equal(true, value.Value); // binary indicator
        Assert.Equal("Armed - Binary", value.Metadata!.Label);
        Assert.Equal(ValueKind.Boolean, value.Metadata.Kind);

        Assert.Empty(CcTest.Parse<IndicatorReport>("87030002010203050301", version: 1).GetValues());
    }

    [Fact]
    public void Report_v2_filters_by_supported_properties_and_skips_identify()
    {
        var report = CcTest.Parse<IndicatorReport>("87030003010132010928500363", version: 4);
        var stored = new Dictionary<ValueId, object?> { [IndicatorCc.SupportedPropertyIds(1)] = new[] { 1 } };
        var value = Assert.Single(report.GetValues(id => stored.GetValueOrDefault(id)));
        Assert.Equal(IndicatorCc.ValueV2(1, 1), value.Id);
        Assert.Equal(0x32, value.Value);
        Assert.Equal(2, report.GetValues().Count()); // without stored data nothing is filtered (sound level 0x28 stays)
    }

    [Fact]
    public void Report_v3_reports_the_timeout()
    {
        var report = CcTest.Parse<IndicatorReport>("87030003300601300705300822", version: 3);
        var timeout = Assert.Single(report.GetValues());
        Assert.Equal(IndicatorCc.Timeout(0x30), timeout.Id);
        Assert.Equal("1m5.34s", timeout.Value);
        Assert.Equal("LCD backlight - Timeout", timeout.Metadata!.Label);
        Assert.Empty(CcTest.Parse<IndicatorReport>("87030003300601300705300822", version: 2).GetValues());
    }

    [Fact]
    public void Manufacturer_defined_indicators_use_their_description()
    {
        var report = CcTest.Parse<IndicatorReport>("870300018001FF", version: 4);
        var stored = new Dictionary<ValueId, object?> { [IndicatorCc.IndicatorDescription(0x80)] = "Ring", [IndicatorCc.SupportedPropertyIds(0x80)] = new[] { 1 } };
        Assert.Equal("Ring - Multilevel", Assert.Single(report.GetValues(id => stored.GetValueOrDefault(id))).Metadata!.Label);
        Assert.Equal("Manufacturer defined 1 - Multilevel", Assert.Single(report.GetValues()).Metadata!.Label);
    }

    [Fact]
    public void Supported_and_description_commands()
    {
        Assert.Equal("870400", CcTest.Hex(new IndicatorSupportedGet(0)));
        var supported = CcTest.Parse<IndicatorSupportedReport>("870530430106");
        Assert.Equal(0x30, supported.IndicatorId);
        Assert.Equal(0x43, supported.NextIndicatorId);
        Assert.Equal([1, 2], supported.SupportedProperties);
        Assert.Equal(supported.SupportedProperties, CcTest.Values(supported)[IndicatorCc.SupportedPropertyIds(0x30)]);
        Assert.Equal("870530430106", CcTest.Hex(supported));
        Assert.Empty(CcTest.Parse<IndicatorSupportedReport>("8705000000").GetValues());
        Assert.True(new IndicatorSupportedGet(0).IsExpectedReport(supported));
        Assert.False(new IndicatorSupportedGet(0x43).IsExpectedReport(supported));

        Assert.Equal("870680", CcTest.Hex(new IndicatorDescriptionGet(0x80)));
        var description = CcTest.Parse<IndicatorDescriptionReport>("870780054142000043", version: 4);
        Assert.Equal("AB", description.Description);
        Assert.Equal("AB", CcTest.Values(description)[IndicatorCc.IndicatorDescription(0x80)]);
        Assert.True(new IndicatorDescriptionGet(0x80).IsExpectedReport(description));
        Assert.False(new IndicatorDescriptionGet(0x81).IsExpectedReport(description));
        Assert.Equal("870780024142", CcTest.Hex(new IndicatorDescriptionReport(0x80, "AB")));
        Assert.Empty(CcTest.Parse<IndicatorDescriptionReport>("870780024142", version: 3).GetValues());
    }

    [Fact]
    public void Labels_and_timeouts()
    {
        Assert.Equal("Button 1 indication", IndicatorCc.IndicatorLabel(0x43, 2));
        Assert.Equal("Node Identify - On/Off Period: Duration", IndicatorCc.IndicatorLabel(0x50, 3));
        Assert.Equal("Default", IndicatorCc.IndicatorName(0));
        Assert.Equal(new IndicatorTimeout(1, 2, 3.5), IndicatorCc.ParseTimeout("1h2m3.5s"));
        Assert.Equal(new IndicatorTimeout(null, null, 59.99), IndicatorCc.ParseTimeout("75s"));
        Assert.Null(IndicatorCc.ParseTimeout("soon"));
        Assert.Equal("2h", IndicatorCc.FormatTimeout(new IndicatorTimeout(2, 0, 0)));
        Assert.Equal(112, IndicatorTable.Indicators.Count);
        Assert.Equal("Buzzer", IndicatorTable.GetName(0xF0));
    }

    [Fact]
    public void Set_value_hooks()
    {
        Assert.Equal("870117", CcTest.Hex(Def.SetValue!(IndicatorCc.ValueV1(), 23, ValueSetOptions.None)!));
        Assert.Equal("87010003500308500403500506", CcTest.Hex(Def.SetValue(IndicatorCc.Identify(), true, ValueSetOptions.None)!));
        Assert.Equal("87010001300200", CcTest.Hex(Def.SetValue(IndicatorCc.ValueV2(0x30, 2), false, ValueSetOptions.None)!));
        Assert.Equal("87010001300932", CcTest.Hex(Def.SetValue(IndicatorCc.ValueV2(0x30, 9), 50, ValueSetOptions.None)!));
        Assert.Throws<ArgumentException>(() => Def.SetValue(IndicatorCc.ValueV2(0x30, 2), 5, ValueSetOptions.None));
        Assert.Equal("87010003300601300705300822", CcTest.Hex(Def.SetValue(IndicatorCc.Timeout(0x30), "1m5.34s", ValueSetOptions.None)!));
        Assert.Equal("87010004300A00300600300700300800", CcTest.Hex(Def.SetValue(IndicatorCc.Timeout(0x30), "", ValueSetOptions.None)!));
        Assert.Throws<ArgumentException>(() => Def.SetValue(IndicatorCc.Timeout(0x30), "later", ValueSetOptions.None));
        Assert.Null(Def.SetValue(IndicatorCc.SupportedIndicatorIds(), 1, ValueSetOptions.None));
    }

    [Fact]
    public void Timeout_set_checks_supported_properties_when_known()
    {
        Assert.Throws<ArgumentException>(() => IndicatorCc.CreateTimeoutSet(0x30, new IndicatorTimeout(Hours: 1), [6, 7]));
        Assert.Equal("87010002300100300200", CcTest.Hex(IndicatorCc.CreateTimeoutSet(0x30, null, [1, 2])));
    }

    [Fact]
    public void Poll_hooks()
    {
        Assert.Null(Assert.IsType<IndicatorGet>(Def.PollValue!(IndicatorCc.ValueV1())).IndicatorId);
        Assert.Equal((byte)0x30, Assert.IsType<IndicatorGet>(Def.PollValue(IndicatorCc.ValueV2(0x30, 1))).IndicatorId);
        Assert.Equal((byte)0x30, Assert.IsType<IndicatorGet>(Def.PollValue(IndicatorCc.Timeout(0x30))).IndicatorId);
        Assert.Null(Def.PollValue(IndicatorCc.Identify()));
    }

    [Fact]
    public void Interview_scans_indicators_and_descriptions()
    {
        var ctx = new Group1InterviewContext(CommandClasses.Indicator, 4, cmd => cmd switch
        {
            IndicatorSupportedGet { IndicatorId: 0 } => CcTest.Parse<IndicatorSupportedReport>("870530800102"),
            IndicatorSupportedGet { IndicatorId: 0x80 } => CcTest.Parse<IndicatorSupportedReport>("870580000102"),
            IndicatorDescriptionGet => CcTest.Parse<IndicatorDescriptionReport>("8707800452696E67", version: 4),
            IndicatorGet { IndicatorId: 0x30 } => CcTest.Parse<IndicatorReport>("8703000130010A", version: 4),
            IndicatorGet { IndicatorId: 0x80 } => CcTest.Parse<IndicatorReport>("8703000180010B", version: 4),
            _ => null,
        });
        Assert.True(ctx.Interview().IsSuccess);
        Assert.Equal([0x30, 0x80], (IReadOnlyList<int>)ctx.Values[IndicatorCc.SupportedIndicatorIds()]!);
        Assert.Equal("Ring", ctx.Values[IndicatorCc.IndicatorDescription(0x80)]);
        Assert.Equal(10, ctx.Values[IndicatorCc.ValueV2(0x30, 1)]);
        Assert.Equal(11, ctx.Values[IndicatorCc.ValueV2(0x80, 1)]);

        Assert.False(ctx.Metadata[IndicatorCc.Identify()].Readable);

        var timeout = new Group1InterviewContext(CommandClasses.Indicator, 2, _ => null);
        Assert.True(timeout.Interview().IsFailure);
    }

    [Fact]
    public void Properties_the_indicator_is_not_known_to_support_are_not_stored()
    {
        Assert.Empty(CcTest.Parse<IndicatorReport>("87030003300601300705300822", version: 4).GetValues(_ => null));
        Assert.Empty(CcTest.Parse<IndicatorReport>("8703000130010A", version: 4).GetValues(_ => null));
    }

    [Fact]
    public void Timeout_value_is_checked_against_the_stored_supported_properties()
    {
        var options = new ValueSetOptions
        {
            StoredValues = new Dictionary<ValueId, object?> { [IndicatorCc.SupportedPropertyIds(0x30, 1)] = new[] { 1, 7 } },
        };
        Assert.Equal("87010001300705", CcTest.Hex(Def.SetValue!(IndicatorCc.Timeout(0x30, 1), "5s", options)!));
        Assert.Throws<ArgumentException>(() => Def.SetValue(IndicatorCc.Timeout(0x30, 1), "1h", options));
        Assert.Throws<ArgumentException>(() => Def.SetValue(IndicatorCc.Timeout(0x31, 1), "5s", options)); // nothing known
        Assert.Equal("87010002300100300700", CcTest.Hex(Def.SetValue(IndicatorCc.Timeout(0x30, 1), "", options)!));
    }

    [Fact]
    public void More_than_31_objects_or_numbers_outside_a_byte_are_rejected()
    {
        var objects = Enumerable.Range(0, 32).Select(i => new IndicatorObject(0x30, (byte)i, 0)).ToList();
        Assert.Throws<ArgumentException>(() => new IndicatorSet(objects));
        Assert.Equal(31, new IndicatorSet(objects[..31]).Values!.Count);
        Assert.Throws<ArgumentException>(() => Def.SetValue!(IndicatorCc.ValueV2(0x30, 1), 256, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => Def.SetValue!(IndicatorCc.ValueV1(), -1, ValueSetOptions.None));
    }
}
