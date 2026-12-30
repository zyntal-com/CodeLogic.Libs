using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Cc;

public class ColorSwitchCcTests
{
    // Vectors from zwave-js packages/zwave-js/src/lib/test/cc/ColorSwitchCC.test.ts.

    [Fact]
    public void SupportedGet_and_report()
    {
        Assert.Equal("3301", CcTest.Hex(new ColorSwitchSupportedGet()));
        var report = CcTest.Parse<ColorSwitchSupportedReport>("33021F01");
        Assert.Equal(
            [ColorComponent.WarmWhite, ColorComponent.ColdWhite, ColorComponent.Red, ColorComponent.Green, ColorComponent.Blue, ColorComponent.Index],
            report.SupportedColorComponents);
        Assert.Equal("33021F01", CcTest.Hex(report));
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 8 }, (int[])CcTest.Values(report)[ColorSwitchCc.SupportedColorComponentsValue()]!);
    }

    [Fact]
    public void Get_matches_only_the_same_component()
    {
        var get = new ColorSwitchGet(ColorComponent.Red);
        Assert.Equal("330302", CcTest.Hex(get));
        Assert.True(get.IsExpectedReport(CcTest.Parse<ColorSwitchReport>("330402FF")));
        Assert.False(get.IsExpectedReport(CcTest.Parse<ColorSwitchReport>("330403FF")));
    }

    [Fact]
    public void Report_v1_and_v3()
    {
        var v1 = CcTest.Parse<ColorSwitchReport>("330402FF");
        Assert.Equal(ColorComponent.Red, v1.ColorComponent);
        Assert.Equal(255, v1.CurrentValue);
        Assert.Null(v1.TargetValue);
        Assert.Null(v1.Duration);
        Assert.Single(v1.GetValues());

        var v3 = CcTest.Parse<ColorSwitchReport>("33040280FF01");
        Assert.Equal(128, v3.CurrentValue);
        Assert.Equal((byte)255, v3.TargetValue);
        Assert.Equal(TimeSpan.FromSeconds(1), v3.Duration!.Value.Value);
        var values = CcTest.Values(v3);
        Assert.Equal(128, values[ColorSwitchCc.CurrentColorChannelValue(ColorComponent.Red)]);
        Assert.Equal(255, values[ColorSwitchCc.TargetColorChannelValue(ColorComponent.Red)]);
        Assert.Equal(v3.Duration, values[ColorSwitchCc.DurationValue()]);
        Assert.Equal("Current value (Red)", v3.GetValues().First().Metadata!.Label);
        Assert.Equal("33040280FF01", CcTest.Hex(v3));
    }

    [Fact]
    public void Report_with_an_unknown_component_is_unknown()
    {
        Assert.NotNull(CcTest.Parse<UnknownCommand>("33040AFF").Reason);
        Assert.NotNull(CcTest.Parse<UnknownCommand>("330402").Reason);
    }

    [Fact]
    public void Set_always_adds_the_duration()
    {
        var noDuration = new ColorSwitchSet([new(ColorComponent.Red, 128), new(ColorComponent.Green, 255)]);
        Assert.Equal("330502028003FFFF", CcTest.Hex(noDuration));
        var withDuration = new ColorSwitchSet([new(ColorComponent.Red, 128), new(ColorComponent.Green, 255)], Duration.FromTime(TimeSpan.FromSeconds(1)));
        Assert.Equal("330502028003FF01", CcTest.Hex(withDuration, version: 2));

        var parsed = CcTest.Parse<ColorSwitchSet>("330502028003FF01");
        Assert.Equal(2, parsed.Colors.Count);
        Assert.Equal(ColorComponent.Green, parsed.Colors[1].Key);
        Assert.Equal(255, parsed.Colors[1].Value);
        Assert.Equal(TimeSpan.FromSeconds(1), parsed.Duration!.Value.Value);
    }

    [Fact]
    public void Set_from_hex()
    {
        Assert.Equal("33050302FF03800400FF", CcTest.Hex(ColorSwitchSet.FromHex("#ff8000")));
        Assert.Equal("33050302010302040305", CcTest.Hex(ColorSwitchSet.FromHex("010203", Duration.FromTime(TimeSpan.FromSeconds(5)))));
        Assert.Throws<ArgumentException>(() => ColorSwitchSet.FromHex("#ff80"));
    }

    [Fact]
    public void Level_change_commands()
    {
        var start = new ColorSwitchStartLevelChange(ColorComponent.Red, ColorLevelChangeDirection.Up, true, 5, Duration.FromTime(TimeSpan.FromSeconds(1)));
        Assert.Equal("33062002050" + "1", CcTest.Hex(start, version: 3));
        var parsed = CcTest.Parse<ColorSwitchStartLevelChange>("3306400305");
        Assert.Equal(ColorLevelChangeDirection.Down, parsed.Direction);
        Assert.False(parsed.IgnoreStartLevel);
        Assert.Equal(ColorComponent.Green, parsed.ColorComponent);
        Assert.Null(parsed.Duration);

        Assert.Equal("330702", CcTest.Hex(new ColorSwitchStopLevelChange(ColorComponent.Red)));
        Assert.Equal(ColorComponent.Blue, CcTest.Parse<ColorSwitchStopLevelChange>("330704").ColorComponent);
    }

    [Fact]
    public void Set_value_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.ColorSwitch)!;
        var options = new ValueSetOptions { TransitionDuration = Duration.FromTime(TimeSpan.FromSeconds(2)) };

        var single = Assert.IsType<ColorSwitchSet>(def.SetValue!(ColorSwitchCc.TargetColorChannelValue(ColorComponent.Blue, 1), 50, options));
        Assert.Equal("3305010432" + "02", CcTest.Hex(single, version: 3));

        var compound = Assert.IsType<ColorSwitchSet>(def.SetValue(ColorSwitchCc.TargetColorValue(), new Dictionary<string, int> { ["red"] = 1, ["warmWhite"] = 2 }, ValueSetOptions.None));
        Assert.Equal("3305020201" + "0002FF", CcTest.Hex(compound));
        Assert.Null(def.SetValue(ColorSwitchCc.TargetColorValue(), new Dictionary<string, int>(), ValueSetOptions.None));

        // zwave-js issue #4811: non-numeric channel values are rejected.
        Assert.Throws<ArgumentException>(() => def.SetValue(ColorSwitchCc.TargetColorValue(), new Dictionary<string, object?> { ["red"] = null }, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(ColorSwitchCc.TargetColorValue(), new Dictionary<string, int> { ["pink"] = 1 }, ValueSetOptions.None));
        Assert.Throws<ArgumentException>(() => def.SetValue(ColorSwitchCc.TargetColorValue(), 5, ValueSetOptions.None));

        var hex = Assert.IsType<ColorSwitchSet>(def.SetValue(ColorSwitchCc.HexColorValue(), "00ff00", ValueSetOptions.None));
        Assert.Equal(3, hex.Colors.Count);
        Assert.Throws<ArgumentException>(() => def.SetValue(ColorSwitchCc.HexColorValue(), 5, ValueSetOptions.None));
        Assert.Null(def.SetValue(ColorSwitchCc.CurrentColorValue(), "00ff00", ValueSetOptions.None));

        Assert.Equal(ColorSwitchCc.CurrentColorChannelValue(ColorComponent.Red, 1), def.CurrentValueFor!(ColorSwitchCc.TargetColorChannelValue(ColorComponent.Red, 1)));
        Assert.Null(def.CurrentValueFor(ColorSwitchCc.TargetColorValue()));
    }

    [Fact]
    public void Poll_hook_needs_a_component()
    {
        var def = CcRegistry.Get(CommandClasses.ColorSwitch)!;
        var get = Assert.IsType<ColorSwitchGet>(def.PollValue!(ColorSwitchCc.CurrentColorChannelValue(ColorComponent.Amber)));
        Assert.Equal(ColorComponent.Amber, get.ColorComponent);
        Assert.IsType<ColorSwitchGet>(def.PollValue(ColorSwitchCc.TargetColorChannelValue(ColorComponent.Red)));
        Assert.Null(def.PollValue(ColorSwitchCc.CurrentColorValue()));
        Assert.Null(def.PollValue(ColorSwitchCc.HexColorValue()));
    }

    [Fact]
    public async Task Interview_queries_each_color_and_builds_compound_and_hex_values()
    {
        var levels = new Dictionary<ColorComponent, byte> { [ColorComponent.Red] = 0x12, [ColorComponent.Green] = 0x34, [ColorComponent.Blue] = 0x56, [ColorComponent.WarmWhite] = 7 };
        var ctx = new FakeInterviewContextCsp(CommandClasses.ColorSwitch, 3, cmd => cmd switch
        {
            ColorSwitchSupportedGet => CcTest.Parse<ColorSwitchSupportedReport>("33021D00"), // warm white, red, green, blue
            ColorSwitchGet g => new ColorSwitchReport(g.ColorComponent, levels[g.ColorComponent], (byte)(levels[g.ColorComponent] + 1), Duration.FromTime(TimeSpan.Zero)),
            _ => null,
        });
        var result = await ColorSwitchCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None);
        Assert.True(result.IsSuccess);
        Assert.Equal(4, ctx.Sent.OfType<ColorSwitchGet>().Count());
        Assert.Equal(true, ctx.Values[ColorSwitchCc.SupportsHexColorValue()]);
        Assert.Equal("123456", ctx.Values[ColorSwitchCc.HexColorValue()]);
        var current = Assert.IsType<Dictionary<string, int>>(ctx.Values[ColorSwitchCc.CurrentColorValue()]);
        Assert.Equal(new Dictionary<string, int> { ["warmWhite"] = 7, ["red"] = 0x12, ["green"] = 0x34, ["blue"] = 0x56 }, current);
        var target = Assert.IsType<Dictionary<string, int>>(ctx.Values[ColorSwitchCc.TargetColorValue()]);
        Assert.Equal(0x13, target["red"]);
        Assert.Equal(0x34, ctx.Values[ColorSwitchCc.CurrentColorChannelValue(ColorComponent.Green)]);
        Assert.Equal("Target value (Warm White)", ctx.Metadata[ColorSwitchCc.TargetColorChannelValue(ColorComponent.WarmWhite)].Label);
        Assert.True(ctx.Metadata.ContainsKey(ColorSwitchCc.HexColorValue()));
    }

    [Fact]
    public async Task Interview_stops_without_supported_colors()
    {
        var ctx = new FakeInterviewContextCsp(CommandClasses.ColorSwitch, 3, _ => null);
        Assert.True((await ColorSwitchCc.Definition.Interviewer!.InterviewAsync(ctx, CancellationToken.None)).IsSuccess);
        Assert.Single(ctx.Sent);
        Assert.Empty(ctx.Metadata);
    }

    [Fact]
    public void Reports_update_the_compound_and_hex_colors()
    {
        var stored = new Dictionary<ValueId, object?>
        {
            [ColorSwitchCc.SupportsHexColorValue()] = true,
            [ColorSwitchCc.HexColorValue()] = "102030",
            [ColorSwitchCc.CurrentColorValue()] = new Dictionary<string, int> { ["red"] = 0x10, ["green"] = 0x20, ["blue"] = 0x30 },
        };
        var values = CcTest.Parse<ColorSwitchReport>("33040380FF00").GetValues(id => stored.GetValueOrDefault(id)).ToDictionary(v => v.Id, v => v.Value);
        Assert.Equal(0x80, values[ColorSwitchCc.CurrentColorChannelValue(ColorComponent.Green)]);
        Assert.Equal(new Dictionary<string, int> { ["red"] = 0x10, ["green"] = 0x80, ["blue"] = 0x30 }, values[ColorSwitchCc.CurrentColorValue()]);
        Assert.Equal(new Dictionary<string, int> { ["green"] = 0xFF }, values[ColorSwitchCc.TargetColorValue()]);
        Assert.Equal("108030", values[ColorSwitchCc.HexColorValue()]);

        // White does not change the hex color, and a node without RGB has none.
        Assert.DoesNotContain(CcTest.Parse<ColorSwitchReport>("330400FF").GetValues(id => stored.GetValueOrDefault(id)), v => v.Id == ColorSwitchCc.HexColorValue());
        Assert.DoesNotContain(CcTest.Parse<ColorSwitchReport>("330402FF").GetValues(_ => null), v => v.Id == ColorSwitchCc.HexColorValue());
    }

    [Fact]
    public void A_compound_color_that_is_not_stored_is_built_from_the_channels()
    {
        var stored = new Dictionary<ValueId, object?>
        {
            [ColorSwitchCc.CurrentColorChannelValue(ColorComponent.Red)] = 1,
            [ColorSwitchCc.CurrentColorChannelValue(ColorComponent.Blue)] = 3,
        };
        var current = CcTest.Parse<ColorSwitchReport>("33040302").GetValues(id => stored.GetValueOrDefault(id)).Single(v => v.Id == ColorSwitchCc.CurrentColorValue());
        Assert.Equal(new Dictionary<string, int> { ["red"] = 1, ["green"] = 2, ["blue"] = 3 }, current.Value);
    }

    [Fact]
    public void Compound_sets_leave_out_components_the_node_does_not_have()
    {
        var def = CcRegistry.Get(CommandClasses.ColorSwitch)!;
        var options = new ValueSetOptions { StoredValues = new Dictionary<ValueId, object?> { [ColorSwitchCc.SupportedColorComponentsValue()] = new[] { 2, 3, 4 } } };
        var set = def.SetValue!(ColorSwitchCc.TargetColorValue(), new Dictionary<string, int> { ["warmWhite"] = 5, ["red"] = 1 }, options)!;
        Assert.Equal("33050102" + "01FF", CcTest.Hex(set));
        Assert.Null(def.SetValue(ColorSwitchCc.TargetColorValue(), new Dictionary<string, int> { ["warmWhite"] = 5 }, options));
    }

    [Fact]
    public void Values_after_a_set()
    {
        var stored = new Dictionary<ValueId, object?>
        {
            [ColorSwitchCc.SupportsHexColorValue(1)] = true,
            [ColorSwitchCc.CurrentColorValue(1)] = new Dictionary<string, int> { ["warmWhite"] = 7 },
        };
        var values = ColorSwitchCc.ValuesAfterSet(ColorSwitchSet.FromHex("#ff8000"), 1, id => stored.GetValueOrDefault(id)).ToDictionary(v => v.Id, v => v.Value);
        Assert.Equal(0x80, values[ColorSwitchCc.CurrentColorChannelValue(ColorComponent.Green, 1)]);
        Assert.Equal(new Dictionary<string, int> { ["warmWhite"] = 7, ["red"] = 0xFF, ["green"] = 0x80, ["blue"] = 0 }, values[ColorSwitchCc.CurrentColorValue(1)]);
        Assert.Equal(new Dictionary<string, int> { ["red"] = 0xFF, ["green"] = 0x80, ["blue"] = 0 }, values[ColorSwitchCc.TargetColorValue(1)]);
        Assert.Equal("ff8000", values[ColorSwitchCc.HexColorValue(1)]);
    }
}

/// <summary>A scripted <see cref="ICcInterviewContext"/> for the Color Switch, Sound Switch and Protection tests.</summary>
internal sealed class FakeInterviewContextCsp(CommandClasses cc, byte version, Func<CommandClass, CommandClass?> respond) : ICcInterviewContext
{
    public List<CommandClass> Sent { get; } = [];
    public Dictionary<ValueId, object?> Values { get; } = [];
    public Dictionary<ValueId, ValueMetadata> Metadata { get; } = [];

    public ushort NodeId => 2;
    public byte EndpointIndex => 0;
    public CommandClasses CommandClass => cc;
    public byte Version => version;
    public CcContext CcContext { get; } = CcTest.Context(version);
    public bool IsListeningOrFlirs => true;
    public IReadOnlyList<byte> EndpointIndexes => [];
    public bool Supports(CommandClasses other) => other == cc;
    public bool Controls(CommandClasses other) => false;
    public byte VersionOf(CommandClasses other) => other == cc ? version : (byte)0;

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
                if (!v.IsEvent) Values[v.Id] = v.Value;
                if (v.Metadata is not null) Metadata.TryAdd(v.Id, v.Metadata);
            }
            return Task.FromResult<Result<TReport>>(report);
        }
        return Task.FromResult<Result<TReport>>(Error.Timeout("test.timeout", "No response"));
    }

    public object? GetValue(ValueId id) => Values.GetValueOrDefault(id);
    public void SetValue(ValueId id, object? value) => Values[id] = value;
    public void SetMetadata(ValueId id, ValueMetadata metadata) => Metadata[id] = metadata;
    public void SetSupported(CommandClasses other, bool supported) { }
    public void SetVersion(CommandClasses other, byte v) { }
    public void Log(string message) { }
}
