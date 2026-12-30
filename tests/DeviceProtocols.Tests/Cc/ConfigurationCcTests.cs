using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Cc;

// zwave-js has no byte-level unit tests for Configuration CC; the vectors are derived from the spec
// (SDS13781 Configuration Command Class, versions 1-4).
public class ConfigurationCcTests
{
    [Fact]
    public void Get_serializes_and_matches_only_the_same_parameter()
    {
        var get = new ConfigurationGet(13);
        Assert.Equal("70050D", CcTest.Hex(get));
        Assert.True(get.IsExpectedReport(CcTest.Parse<ConfigurationReport>("70060D0105")));
        Assert.False(get.IsExpectedReport(CcTest.Parse<ConfigurationReport>("70060E0105")));
        Assert.True(new ConfigurationGet(1, allowUnexpectedResponse: true).IsExpectedReport(CcTest.Parse<ConfigurationReport>("70060E0105")));
        Assert.Equal(13, CcTest.Parse<ConfigurationGet>("70050D").Parameter);
    }

    [Fact]
    public void Set_serializes_values_and_reset()
    {
        Assert.Equal("7004010105", CcTest.Hex(new ConfigurationSet(1, 5, 1)));
        Assert.Equal("7004020200C8", CcTest.Hex(new ConfigurationSet(2, 200, 2)));
        Assert.Equal("70040202FF38", CcTest.Hex(new ConfigurationSet(2, -200, 2)));
        Assert.Equal("70040301C8", CcTest.Hex(new ConfigurationSet(3, 200, 1, ConfigValueFormat.UnsignedInteger)));
        Assert.Equal("70040404FFFFFFFF", CcTest.Hex(new ConfigurationSet(4, 0xFFFFFFFF, 4, ConfigValueFormat.UnsignedInteger)));
        Assert.Equal("7004058100", CcTest.Hex(ConfigurationSet.Reset(5)));

        // Values that do not fit throw immediately
        Assert.Throws<ArgumentException>(() => new ConfigurationSet(1, 200, 1));
        Assert.Throws<ArgumentException>(() => new ConfigurationSet(1, -1, 1, ConfigValueFormat.UnsignedInteger));
        Assert.ThrowsAny<ArgumentException>(() => new ConfigurationSet(256, 1, 1));
    }

    [Fact]
    public void Set_parses()
    {
        var set = CcTest.Parse<ConfigurationSet>("70040202FF38");
        Assert.Equal(2, set.Parameter);
        Assert.Equal(-200, set.Value);
        Assert.Equal(2, set.ValueSize);
        Assert.False(set.ResetToDefault);
        Assert.True(CcTest.Parse<ConfigurationSet>("7004058100").ResetToDefault);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("7004010005").Reason); // size 0
    }

    [Fact]
    public void Report_parses_signed_and_reports_the_value()
    {
        var report = CcTest.Parse<ConfigurationReport>("70060D02FF38");
        Assert.Equal(13, report.Parameter);
        Assert.Equal(-200, report.Value);
        Assert.Equal(2, report.ValueSize);
        Assert.Equal(-200L, CcTest.Values(report)[ConfigurationCc.ParamValue(13)]);
        Assert.Equal("70060D02FF38", CcTest.Hex(new ConfigurationReport(13, -200, 2)));

        Assert.Equal(-1, CcTest.Parse<ConfigurationReport>("70060104FFFFFFFF").Value);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("70060D02FF").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("70060D00").Reason);
    }

    [Fact]
    public void Report_stores_integer_limits_only_below_version_3()
    {
        var v1 = CcTest.Parse<ConfigurationReport>("7006010205DC", version: 1).GetValues().Single();
        Assert.Equal(-32768, v1.Metadata!.Min);
        Assert.Equal(32767, v1.Metadata.Max);
        Assert.Equal(1500L, v1.Value);

        var v3 = CcTest.Parse<ConfigurationReport>("7006010205DC", version: 3).GetValues().Single();
        Assert.Null(v3.Metadata);
    }

    [Fact]
    public void BulkSet_serializes_and_parses()
    {
        var set = new ConfigurationBulkSet([1, 2], [1, -2], 2, handshake: true);
        Assert.Equal("7007000102420001FFFE", CcTest.Hex(set));
        Assert.True(set.ExpectsReport);
        Assert.True(set.IsExpectedReport(CcTest.Parse<ConfigurationBulkReport>("7009000101004101")));
        Assert.False(new ConfigurationBulkSet([1], [1], 1).ExpectsReport);

        Assert.Equal("70070005028100" + "00", CcTest.Hex(ConfigurationBulkSet.Reset([5, 6])));
        Assert.Throws<ArgumentException>(() => new ConfigurationBulkSet([1, 3], [1, 2], 1));
        Assert.Throws<ArgumentException>(() => new ConfigurationBulkSet([], [], 1));

        var parsed = CcTest.Parse<ConfigurationBulkSet>("7007000102420001FFFE");
        Assert.Equal([1, 2], parsed.Parameters);
        Assert.Equal([1L, -2L], parsed.Values);
        Assert.True(parsed.Handshake);
        Assert.True(CcTest.Parse<ConfigurationBulkSet>("70070005028100").ResetToDefault);
    }

    [Fact]
    public void BulkGet_serializes_sorted_consecutive_parameters()
    {
        Assert.Equal("7008010003", CcTest.Hex(new ConfigurationBulkGet([258, 256, 257])));
        Assert.Throws<ArgumentException>(() => new ConfigurationBulkGet([1, 3]));
        Assert.Equal([256, 257, 258], CcTest.Parse<ConfigurationBulkGet>("7008010003").Parameters);
        Assert.True(new ConfigurationBulkGet([1]).IsExpectedReport(CcTest.Parse<ConfigurationBulkReport>("7009000101000105")));
    }

    [Fact]
    public void BulkReport_parses_values_and_merges_segments()
    {
        var first = CcTest.Parse<ConfigurationBulkReport>("700900010201C105FF");
        Assert.Equal(1, first.ReportsToFollow);
        Assert.True(first.DefaultValues);
        Assert.True(first.IsHandshakeResponse);
        Assert.Equal(5, first.Values[1]);
        Assert.Equal(-1, first.Values[2]);
        var values = CcTest.Values(first);
        Assert.Equal(5L, values[ConfigurationCc.ParamValue(1)]);
        Assert.Equal(-1L, values[ConfigurationCc.ParamValue(2)]);

        var second = CcTest.Parse<ConfigurationBulkReport>("700900030100C107");
        var merged = ConfigurationBulkReport.Merge([first, second]);
        Assert.Equal(3, merged.Values.Count);
        Assert.Equal(7, merged.Values[3]);

        Assert.Equal("700900010200C105FF", CcTest.Hex(new ConfigurationBulkReport(new Dictionary<int, long> { [1] = 5, [2] = -1 }, 1, 0, true, true)));
        Assert.Empty(CcTest.Parse<ConfigurationBulkReport>("70090000000000").Values);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("70090001010003").Reason); // size 3 is invalid
    }

    [Fact]
    public void Name_get_and_report()
    {
        Assert.Equal("700A0101", CcTest.Hex(new ConfigurationNameGet(257)));
        Assert.Equal(257, CcTest.Parse<ConfigurationNameGet>("700A0101").Parameter);

        var report = CcTest.Parse<ConfigurationNameReport>("700B000100" + Convert.ToHexString("Test\u0007 param\0xyz"u8.ToArray()));
        Assert.Equal(1, report.Parameter);
        Assert.Equal("Test param", report.Name);
        Assert.Equal("700B000100" + Convert.ToHexString("LED"u8.ToArray()), CcTest.Hex(new ConfigurationNameReport(1, "LED")));
        Assert.NotNull(CcTest.Parse<UnknownCommand>("700B000101").Reason); // more reports follow but no text

        var a = CcTest.Parse<ConfigurationNameReport>("700B000101" + Convert.ToHexString("Test pa"u8.ToArray()));
        var b = CcTest.Parse<ConfigurationNameReport>("700B000100" + Convert.ToHexString("rameter"u8.ToArray()));
        Assert.Equal("Test parameter", ConfigurationNameReport.Merge([a, b]).Name);
    }

    [Fact]
    public void Info_get_and_report_keep_newlines()
    {
        Assert.Equal("700C0002", CcTest.Hex(new ConfigurationInfoGet(2)));
        var report = CcTest.Parse<ConfigurationInfoReport>("700D000200" + Convert.ToHexString("Line 1\r\nLine\t2"u8.ToArray()));
        Assert.Equal("Line 1\nLine2", report.Info);
        var a = CcTest.Parse<ConfigurationInfoReport>("700D000201" + Convert.ToHexString("A\r"u8.ToArray()));
        var b = CcTest.Parse<ConfigurationInfoReport>("700D000200" + Convert.ToHexString("\nB"u8.ToArray()));
        Assert.Equal("A\nB", ConfigurationInfoReport.Merge([a, b]).Info);
    }

    [Fact]
    public void Properties_get_and_report()
    {
        Assert.Equal("700E0000", CcTest.Hex(new ConfigurationPropertiesGet(0)));

        // V4: unsigned, 1 byte, min 0, max 10, default 5, next 2, read-only + alters capabilities, advanced
        var v4 = CcTest.Parse<ConfigurationPropertiesReport>("700F0001C9000A05000201");
        Assert.Equal(1, v4.Parameter);
        Assert.Equal(ConfigValueFormat.UnsignedInteger, v4.ValueFormat);
        Assert.Equal(1, v4.ValueSize);
        Assert.Equal(0, v4.MinValue);
        Assert.Equal(10, v4.MaxValue);
        Assert.Equal(5, v4.DefaultValue);
        Assert.Equal(2, v4.NextParameter);
        Assert.True(v4.AltersCapabilities);
        Assert.True(v4.IsReadonly);
        Assert.True(v4.IsAdvanced);
        Assert.False(v4.NoBulkSupport);
        Assert.Equal("700F0001C9000A05000201", CcTest.Hex(v4));

        // V3: no options byte; signed 2 bytes
        var v3 = CcTest.Parse<ConfigurationPropertiesReport>("700F000202FF9C00640000" + "0003");
        Assert.Equal(-100, v3.MinValue);
        Assert.Equal(100, v3.MaxValue);
        Assert.Equal(0, v3.DefaultValue);
        Assert.Equal(3, v3.NextParameter);
        Assert.Null(v3.IsReadonly);

        // Bit field: min is always 0
        Assert.Equal(0, CcTest.Parse<ConfigurationPropertiesReport>("700F0003190F05040000").MinValue);

        // GH#1309: devices that answer #0 without a next parameter
        var empty = CcTest.Parse<ConfigurationPropertiesReport>("700F000000");
        Assert.Equal(0, empty.ValueSize);
        Assert.Equal(0, empty.NextParameter);
        Assert.Equal(5, CcTest.Parse<ConfigurationPropertiesReport>("700F0000000005").NextParameter);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("700F000103").Reason);
        Assert.Throws<ArgumentException>(() => new ConfigurationPropertiesReport(1, 1, ConfigValueFormat.SignedInteger, 0));
    }

    [Fact]
    public void DefaultReset_serializes()
    {
        Assert.Equal("7001", CcTest.Hex(new ConfigurationDefaultReset()));
        Assert.IsType<ConfigurationDefaultReset>(CcTest.Parse<ConfigurationDefaultReset>("7001"));
    }

    [Fact]
    public void Set_value_uses_the_known_size_and_combines_bit_fields_with_the_stored_ones()
    {
        var def = CcRegistry.Get(CommandClasses.Configuration)!;
        var infos = new Dictionary<int, ConfigurationParameterInfo>
        {
            [101] = new(101, 4, ConfigValueFormat.UnsignedInteger, null, null, null, [0x01, 0x10, 0x20]),
            [111] = new(111, 4, ConfigValueFormat.UnsignedInteger, null, null, null, []),
        };
        var stored = new Dictionary<ValueId, object?>
        {
            [ConfigurationCc.ParameterInfoValue()] = infos,
            [ConfigurationCc.ParamValue(101, 0x01)] = 1L,
            [ConfigurationCc.ParamValue(101, 0x10)] = 0L,
            [ConfigurationCc.ParamValue(101, 0x20)] = 1L,
        };
        var options = ValueSetOptions.None with { StoredValues = stored };

        // A whole parameter goes with its real size, not the smallest that fits.
        var whole = Assert.IsType<ConfigurationSet>(def.SetValue!(ConfigurationCc.ParamValue(111), 600, options));
        Assert.Equal(4, whole.ValueSize);
        Assert.Equal("70046F0400000258", CcTest.Hex(whole));

        // A bit field is written as the whole parameter, with the other fields as stored.
        var partial = Assert.IsType<ConfigurationSet>(def.SetValue(ConfigurationCc.ParamValue(101, 0x10), 1, options));
        Assert.Equal(0x31L, partial.Value);
        Assert.Equal("7004650400000031", CcTest.Hex(partial));
        Assert.Throws<ArgumentException>(() => def.SetValue(ConfigurationCc.ParamValue(101, 0x10), 2, options)); // does not fit one bit

        // A sibling that was never read would be overwritten with 0: refused.
        stored.Remove(ConfigurationCc.ParamValue(101, 0x20));
        var e = Assert.Throws<ArgumentException>(() => def.SetValue(ConfigurationCc.ParamValue(101, 0x10), 1, options));
        Assert.Contains("Read parameter 101 first", e.Message);

        // A value that does not fit the known size is refused.
        infos[5] = new(5, 1, ConfigValueFormat.UnsignedInteger, null, null, null, []);
        Assert.Throws<ArgumentException>(() => def.SetValue(ConfigurationCc.ParamValue(5), 300, options));
    }

    [Fact]
    public void A_report_of_a_parameter_with_bit_fields_is_stored_as_its_fields()
    {
        var infos = new Dictionary<int, ConfigurationParameterInfo> { [101] = new(101, 4, ConfigValueFormat.UnsignedInteger, null, null, null, [0x01, 0x10, 0x80]) };
        var report = new ConfigurationReport(101, 0xF1, 4);
        var values = report.GetValues(id => id == ConfigurationCc.ParameterInfoValue() ? infos : null).ToDictionary(u => u.Id, u => u.Value);
        Assert.Equal(1L, values[ConfigurationCc.ParamValue(101, 0x01)]);
        Assert.Equal(1L, values[ConfigurationCc.ParamValue(101, 0x10)]);
        Assert.Equal(1L, values[ConfigurationCc.ParamValue(101, 0x80)]);
        Assert.False(values.ContainsKey(ConfigurationCc.ParamValue(101)));
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.Configuration)!;
        Assert.Equal(4, def.ImplementedVersion);
        var set = Assert.IsType<ConfigurationSet>(def.SetValue!(ConfigurationCc.ParamValue(3), 300, ValueSetOptions.None));
        Assert.Equal(3, set.Parameter);
        Assert.Equal(2, set.ValueSize);
        Assert.Equal(300, set.Value);
        var bulk = Assert.IsType<ConfigurationBulkSet>(def.SetValue(ConfigurationCc.ParamValue(300), -5, ValueSetOptions.None));
        Assert.True(bulk.Handshake);
        Assert.Equal("7007012C0141FB", CcTest.Hex(bulk));
        var lone = Assert.IsType<ConfigurationSet>(def.SetValue(ConfigurationCc.ParamValue(3, 0x01), 1, ValueSetOptions.None)); // a partial without known siblings
        Assert.Equal((1L, 1, ConfigValueFormat.UnsignedInteger), (lone.Value!.Value, lone.ValueSize!.Value, lone.ValueFormat!.Value));
        Assert.Null(def.SetValue(ConfigurationCc.ParameterInfoValue(), 1, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(ConfigurationCc.ParamValue(3), "x", ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(ConfigurationCc.ParamValue(3), 1.5, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(ConfigurationCc.ParamValue(3), 1L << 40, ValueSetOptions.None));

        Assert.Equal(7, Assert.IsType<ConfigurationGet>(def.PollValue!(ConfigurationCc.ParamValue(7))).Parameter);
        Assert.Equal([400], Assert.IsType<ConfigurationBulkGet>(def.PollValue(ConfigurationCc.ParamValue(400))).Parameters);
        Assert.IsType<ConfigurationGet>(def.PollValue(ConfigurationCc.ParamValue(7, 0x02)));
        Assert.Null(def.PollValue(ConfigurationCc.ParameterInfoValue()));
    }

    [Fact]
    public void Partial_helpers_match_zwave_js()
    {
        Assert.Equal(3, ConfigurationCc.ParsePartial(0b0110_0000, 0b0110_0000, signed: false));
        Assert.Equal(-1, ConfigurationCc.ParsePartial(0b0110_0000, 0b0110_0000, signed: true));
        Assert.Equal(0b0110_0000, ConfigurationCc.EncodePartial(0b0100_0000, 0b10, 0b0011_0000));
        Assert.Equal(2, ConfigurationCc.MinIntegerSize(200, signed: true));
        Assert.Equal(1, ConfigurationCc.MinIntegerSize(200, signed: false));
        Assert.Null(ConfigurationCc.MinIntegerSize(-1, signed: false));
    }

    [Fact]
    public async Task Interview_v4_discovers_parameters_and_queries_values()
    {
        var ctx = new FakeInterviewContext(4, cc => cc switch
        {
            ConfigurationPropertiesGet { Parameter: 0 } => Props("700F000000" + "0001"),
            // #1: bit field, bits 0 and 2, default bit 2
            ConfigurationPropertiesGet { Parameter: 1 } => Props("700F000119000504" + "000201"),
            // #2: unsigned, 1 byte, 0-200, default 100, read-only
            ConfigurationPropertiesGet { Parameter: 2 } => Props("700F00024900C864" + "000300"),
            // #3: unassigned, next 1 (some devices loop back) -> stop
            ConfigurationPropertiesGet { Parameter: 3 } => Props("700F00030000" + "01"),
            ConfigurationNameGet { Parameter: 1 } => new ConfigurationNameReport(1, "Flags"),
            ConfigurationNameGet { Parameter: 2 } => new ConfigurationNameReport(2, "Level"),
            ConfigurationInfoGet { Parameter: 1 } => new ConfigurationInfoReport(1, "Some flags"),
            ConfigurationInfoGet => null, // no response
            ConfigurationGet { Parameter: 1 } => new ConfigurationReport(1, 5, 1),
            ConfigurationGet { Parameter: 2 } => new ConfigurationReport(2, -56, 1), // 200 read as signed
            _ => null,
        });

        var result = await CcRegistry.Get(CommandClasses.Configuration)!.Interviewer!.InterviewAsync(ctx, CancellationToken.None);
        Assert.True(result.IsSuccess);

        var bit0 = ctx.Metadata[ConfigurationCc.ParamValue(1, 1)];
        Assert.Equal("Flags - 1 (bit 0)", bit0.Label);
        Assert.Equal("Some flags", bit0.Description);
        Assert.Equal(0L, bit0.Default);
        Assert.Equal(1, bit0.Max);
        var bit2 = ctx.Metadata[ConfigurationCc.ParamValue(1, 4)];
        Assert.Equal("Flags - 4 (bit 2)", bit2.Label);
        Assert.Equal("Refer to Flags - 1 (bit 0)", bit2.Description);
        Assert.Equal(1L, bit2.Default);
        Assert.False(ctx.Metadata.ContainsKey(ConfigurationCc.ParamValue(1, 2)));

        var level = ctx.Metadata[ConfigurationCc.ParamValue(2)];
        Assert.Equal("Level", level.Label);
        Assert.Null(level.Description);
        Assert.False(level.Writeable);
        Assert.Equal(200, level.Max);
        Assert.True(level.AllowManualEntry);
        Assert.Equal(100L, level.Default);
        Assert.False(ctx.Metadata.ContainsKey(ConfigurationCc.ParamValue(3)));

        var infos = Assert.IsAssignableFrom<IReadOnlyDictionary<int, ConfigurationParameterInfo>>(ctx.Values[ConfigurationCc.ParameterInfoValue()]);
        Assert.Equal([1, 2], infos.Keys.Order());
        Assert.Equal(ConfigValueFormat.BitField, infos[1].Format);
        Assert.Equal([1L, 4L], infos[1].BitMasks);
        Assert.Equal(false, infos[2].RequiresReInclusion);
        Assert.Equal(false, infos[2].IsAdvanced);

        // Values: bit field split into partials, unsigned value re-interpreted
        Assert.Equal(1L, ctx.Values[ConfigurationCc.ParamValue(1, 1)]);
        Assert.Equal(1L, ctx.Values[ConfigurationCc.ParamValue(1, 4)]);
        Assert.Equal(200L, ctx.Values[ConfigurationCc.ParamValue(2)]);
        Assert.Contains(ctx.Sent, c => c is ConfigurationGet { Parameter: 2 });
    }

    [Fact]
    public async Task Interview_v3_ignores_v4_options_and_v2_skips()
    {
        var ctx = new FakeInterviewContext(3, cc => cc switch
        {
            ConfigurationPropertiesGet { Parameter: 0 } => Props("700F000000" + "0001"),
            ConfigurationPropertiesGet { Parameter: 1 } => Props("700F00014900C864" + "000000"),
            ConfigurationGet { Parameter: 1 } => new ConfigurationReport(1, 5, 1),
            _ => null,
        });
        Assert.True((await CcRegistry.Get(CommandClasses.Configuration)!.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.True(ctx.Metadata[ConfigurationCc.ParamValue(1)].Writeable); // read-only flag ignored below V4
        Assert.Null(ctx.Metadata[ConfigurationCc.ParamValue(1)].Label);

        var v2 = new FakeInterviewContext(2, _ => null);
        Assert.True((await CcRegistry.Get(CommandClasses.Configuration)!.Interviewer!.InterviewAsync(v2, CancellationToken.None)).IsSuccess);
        Assert.Empty(v2.Sent);
    }

    [Fact]
    public async Task Interview_stops_when_the_first_parameter_times_out()
    {
        var ctx = new FakeInterviewContext(4, _ => null);
        Assert.True((await CcRegistry.Get(CommandClasses.Configuration)!.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Single(ctx.Sent);
        Assert.Empty(ctx.Metadata);
    }

    [Fact]
    public async Task Refresh_uses_bulk_get_above_255()
    {
        var ctx = new FakeInterviewContext(4, cc => cc switch
        {
            ConfigurationBulkGet => CcTest.Parse<ConfigurationBulkReport>("70090100010002FF38"),
            _ => null,
        });
        ctx.Values[ConfigurationCc.ParameterInfoValue()] = new Dictionary<int, ConfigurationParameterInfo>
        {
            [256] = new(256, 2, ConfigValueFormat.UnsignedInteger, null, null, null, []),
        };
        Assert.True((await CcRegistry.Get(CommandClasses.Configuration)!.Interviewer!.RefreshValuesAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Equal([256], Assert.IsType<ConfigurationBulkGet>(Assert.Single(ctx.Sent)).Parameters);
        Assert.Equal(65336L, ctx.Values[ConfigurationCc.ParamValue(256)]); // re-interpreted as unsigned
    }

    private static ConfigurationPropertiesReport Props(string hex) => CcTest.Parse<ConfigurationPropertiesReport>(hex);

    private sealed class FakeInterviewContext(byte version, Func<CommandClass, CommandClass?> respond) : ICcInterviewContext
    {
        public Dictionary<ValueId, object?> Values { get; } = [];
        public Dictionary<ValueId, ValueMetadata> Metadata { get; } = [];
        public List<CommandClass> Sent { get; } = [];
        public ushort NodeId => 2;
        public byte EndpointIndex => 0;
        public CommandClasses CommandClass => CommandClasses.Configuration;
        public byte Version => version;
        public CcContext CcContext { get; } = CcTest.Context(version);
        public bool IsListeningOrFlirs => true;
        public IReadOnlyList<byte> EndpointIndexes => [];
        public bool Supports(CommandClasses cc) => cc == CommandClasses.Configuration;
        public bool Controls(CommandClasses cc) => false;
        public byte VersionOf(CommandClasses cc) => cc == CommandClasses.Configuration ? version : (byte)0;

        public Task<Result> SendAsync(CommandClass command, CancellationToken cancellationToken)
        {
            Sent.Add(command);
            return Task.FromResult(Result.Success());
        }

        public Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, CancellationToken cancellationToken) where TReport : CommandClass
        {
            Sent.Add(get);
            if (respond(get) is TReport report && get.IsExpectedReport(report))
            {
                foreach (var v in report.GetValues())
                {
                    Values[v.Id] = v.Value;
                    if (v.Metadata is { } m) Metadata[v.Id] = m;
                }
                return Task.FromResult(Result<TReport>.Success(report));
            }
            return Task.FromResult(Result<TReport>.Failure(Error.Timeout(ZWaveErrors.ResponseTimeout, "timeout")));
        }

        public object? GetValue(ValueId id) => Values.GetValueOrDefault(id);
        public void SetValue(ValueId id, object? value) => Values[id] = value;
        public void SetMetadata(ValueId id, ValueMetadata metadata) => Metadata[id] = metadata;
        public void SetSupported(CommandClasses cc, bool supported) { }
        public void SetVersion(CommandClasses cc, byte version) { }
        public void Log(string message) { }
    }

    [Fact]
    public void Below_version_3_a_report_tells_the_value_size_for_the_next_set()
    {
        var stored = new Dictionary<ValueId, object?>();
        void Store(ConfigurationReport report)
        {
            foreach (var v in report.GetValues(id => stored.GetValueOrDefault(id)).ToList()) stored[v.Id] = v.Value;
        }

        Store(CcTest.Parse<ConfigurationReport>("70060102000A", version: 1));
        Store(CcTest.Parse<ConfigurationReport>("7006020405DC0000", version: 1));
        Assert.Equal(10L, stored[ConfigurationCc.ParamValue(1)]);
        var def = CcRegistry.Get(CommandClasses.Configuration)!;
        var options = new ValueSetOptions { StoredValues = stored };
        Assert.Equal("7004010200" + "05", CcTest.Hex(def.SetValue!(ConfigurationCc.ParamValue(1), 5, options)!)); // 2 bytes, not 1
        Assert.Equal("70040204" + "00000005", CcTest.Hex(def.SetValue(ConfigurationCc.ParamValue(2), 5, options)!));

        // From version 3 the interview knows the size; a report adds nothing. An unknown version counts as the latest one.
        Assert.Single(CcTest.Parse<ConfigurationReport>("70060102000A", version: 3).GetValues(_ => null));
        Assert.Null(Assert.Single(CcTest.Parse<ConfigurationReport>("70060102000A", version: 0).GetValues()).Metadata);
    }

    [Fact]
    public void Bulk_reports_use_the_known_formats()
    {
        var stored = new Dictionary<ValueId, object?>
        {
            [ConfigurationCc.ParameterInfoValue()] = new Dictionary<int, ConfigurationParameterInfo>
            {
                [1] = new(1, 1, ConfigValueFormat.UnsignedInteger, null, null, null, []),
                [2] = new(2, 1, ConfigValueFormat.BitField, null, null, null, [1, 4]),
            },
        };
        var values = CcTest.Parse<ConfigurationBulkReport>("70090001030001C804FF").GetValues(id => stored.GetValueOrDefault(id)).ToDictionary(v => v.Id, v => v.Value);
        Assert.Equal(200L, values[ConfigurationCc.ParamValue(1)]);
        Assert.Equal(0L, values[ConfigurationCc.ParamValue(2, 1)]);
        Assert.Equal(1L, values[ConfigurationCc.ParamValue(2, 4)]);
        Assert.Equal(-1L, values[ConfigurationCc.ParamValue(3)]); // unknown format: signed
        Assert.Equal(4, values.Count);
    }
}
