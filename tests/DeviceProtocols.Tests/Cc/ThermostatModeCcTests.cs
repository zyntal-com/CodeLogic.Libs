using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class ThermostatModeCcTests
{
    [Fact]
    public void Set_serializes_the_mode_and_manufacturer_data()
    {
        Assert.Equal("400101", CcTest.Hex(new ThermostatModeSet(0x01)));
        // Manufacturer data only for mode 0x1F, length in the upper 3 bits.
        Assert.Equal("40015FAABB", CcTest.Hex(new ThermostatModeSet(0x1F, [0xAA, 0xBB])));
        Assert.Equal("400102", CcTest.Hex(new ThermostatModeSet(0x02, [0xAA])));
        // At most 7 bytes.
        Assert.Equal("4001FF01020304050607", CcTest.Hex(new ThermostatModeSet(0x1F, [1, 2, 3, 4, 5, 6, 7, 8])));

        var parsed = CcTest.Parse<ThermostatModeSet>("40015FAABB");
        Assert.Equal(0x1F, parsed.Mode);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, parsed.ManufacturerData);
    }

    [Fact]
    public void Report_parses_mode_and_values()
    {
        var report = CcTest.Parse<ThermostatModeReport>("400303");
        Assert.Equal(0x03, report.Mode);
        Assert.Null(report.ManufacturerData);
        var values = CcTest.Values(report);
        Assert.Equal(3, values[ThermostatModeCc.Mode()]);
        Assert.False(values.ContainsKey(ThermostatModeCc.ManufacturerData()));
        var meta = report.GetValues().Single().Metadata!;
        Assert.Equal("Thermostat mode", meta.Label);
        Assert.True(meta.Writeable);
        Assert.Equal("Auto changeover", meta.States![0x0A]);

        var ms = CcTest.Parse<ThermostatModeReport>("40033F0102", version: 3);
        Assert.Equal(new byte[] { 0x01 }, ms.ManufacturerData);
        Assert.Equal(new byte[] { 0x01 }, (byte[])CcTest.Values(ms)[ThermostatModeCc.ManufacturerData()]!);
        Assert.Equal("40033F01", CcTest.Hex(new ThermostatModeReport(0x1F, [0x01])));

        // Manufacturer data length beyond the payload.
        Assert.NotNull(CcTest.Parse<UnknownCommand>("40037F01").Reason);
    }

    [Fact]
    public void Gets_expect_their_reports()
    {
        Assert.Equal("4002", CcTest.Hex(new ThermostatModeGet()));
        Assert.Equal("4004", CcTest.Hex(new ThermostatModeSupportedGet()));
        Assert.True(new ThermostatModeGet().IsExpectedReport(CcTest.Parse<ThermostatModeReport>("400301")));
        Assert.True(new ThermostatModeSupportedGet().IsExpectedReport(CcTest.Parse<ThermostatModeSupportedReport>("40050F")));
    }

    [Fact]
    public void Supported_report_is_a_bitmask_from_off()
    {
        var report = CcTest.Parse<ThermostatModeSupportedReport>("400507A0");
        Assert.Equal([0, 1, 2, 13, 15], report.SupportedModes);
        Assert.Equal([0, 1, 2, 13, 15], (IReadOnlyList<int>)CcTest.Values(report)[ThermostatModeCc.SupportedModes()]!);
        Assert.Equal("400507A00000", CcTest.Hex(new ThermostatModeSupportedReport([0, 1, 2, 13, 15])));
    }

    [Fact]
    public async Task Interview_sets_the_mode_states_and_reads_the_mode()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.ThermostatMode, 3, get => get switch
        {
            ThermostatModeSupportedGet => "400507",
            ThermostatModeGet => "400302",
            _ => null,
        });
        var result = await ThermostatModeCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None);
        Assert.True(result.IsSuccess);
        Assert.Equal(["4004", "4002"], ctx.SentHex());
        Assert.Equal([0L, 1L, 2L], ctx.Metadata[ThermostatModeCc.Mode()].States!.Keys.Order());
        Assert.Equal(2, ctx.Values[ThermostatModeCc.Mode()]);
    }

    [Fact]
    public async Task Interview_stops_without_supported_modes()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.ThermostatMode, 3, _ => null);
        var result = await ThermostatModeCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None);
        Assert.True(result.IsFailure);
        Assert.Equal(["4004"], ctx.SentHex());
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.ThermostatMode)!;
        Assert.Equal(3, def.ImplementedVersion);
        var set = Assert.IsType<ThermostatModeSet>(def.SetValue!(ThermostatModeCc.Mode(), 1, ValueSetOptions.None));
        Assert.Equal(1, set.Mode);
        Assert.Null(def.SetValue(ThermostatModeCc.SupportedModes(), 1, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(ThermostatModeCc.Mode(), "heat", ValueSetOptions.None));
        Assert.IsType<ThermostatModeGet>(def.PollValue!(ThermostatModeCc.Mode()));
        Assert.Null(def.PollValue(ThermostatModeCc.ManufacturerData()));
    }

    [Fact]
    public async Task Later_reports_keep_the_supported_states_and_add_an_unreported_mode()
    {
        var ctx = new Sg2InterviewContext(CommandClasses.ThermostatMode, 3, get => get is ThermostatModeSupportedGet ? "400507" : "400302");
        Assert.True((await ThermostatModeCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal("Manufacturer data", ctx.Metadata[ThermostatModeCc.ManufacturerData()].Label);

        ctx.Store(CcTest.Parse<ThermostatModeReport>("400301"));
        Assert.Equal([0L, 1L, 2L], ctx.Metadata[ThermostatModeCc.Mode()].States!.Keys);

        // A known mode that was not reported as supported becomes a state, in order.
        ctx.Values[ThermostatModeCc.SupportedModes()] = new[] { 0, 2, 13 }; // int[] after a restart from the cache
        ctx.Store(CcTest.Parse<ThermostatModeReport>("400301"));
        Assert.Equal([0, 1, 2, 13], (IReadOnlyList<int>)ctx.Values[ThermostatModeCc.SupportedModes()]!);
        Assert.Equal([0L, 1L, 2L, 13L], ctx.Metadata[ThermostatModeCc.Mode()].States!.Keys);

        // An unknown mode (0x0E) does not.
        ctx.Store(CcTest.Parse<ThermostatModeReport>("40030E"));
        Assert.Equal(4, ((IReadOnlyList<int>)ctx.Values[ThermostatModeCc.SupportedModes()]!).Count);
        Assert.Equal(14, ctx.Values[ThermostatModeCc.Mode()]);
    }

    [Fact]
    public void Manufacturer_data_is_a_value_from_version_3()
    {
        var old = CcTest.Parse<ThermostatModeReport>("40033F01", version: 2);
        Assert.Equal(new byte[] { 0x01 }, old.ManufacturerData);
        Assert.Single(old.GetValues());
    }

    [Theory]
    [InlineData(257)] // would be sent as "Heat" when cut to 5 bits
    [InlineData(14)]
    [InlineData(-1)]
    [InlineData(1.5)]
    public void Set_value_refuses_unknown_modes(double value) => Assert.Throws<ArgumentException>(() =>
        ThermostatModeCc.Definition.SetValue!(ThermostatModeCc.Mode(), value, ValueSetOptions.None));

    [Fact]
    public void A_supported_mode_without_a_name_stays_a_state() =>
        Assert.Equal("unknown (0x0e)", ThermostatModeCc.ModeMetadata([0, 14]).States![14]);
}
