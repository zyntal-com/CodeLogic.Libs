using System.Collections;
using System.Globalization;
using CL.Zwave.Core;
using CodeLogic.Core.Results;

namespace CL.Zwave.Cc.Application;

// Ported from zwave-js cc/src/cc/ColorSwitchCC.ts (implemented version 3).

/// <summary>Color components of the Color Switch CC.</summary>
public enum ColorComponent : byte
{
    /// <summary>Warm white.</summary>
    WarmWhite = 0,
    /// <summary>Cold white.</summary>
    ColdWhite = 1,
    /// <summary>Red.</summary>
    Red = 2,
    /// <summary>Green.</summary>
    Green = 3,
    /// <summary>Blue.</summary>
    Blue = 4,
    /// <summary>Amber.</summary>
    Amber = 5,
    /// <summary>Cyan.</summary>
    Cyan = 6,
    /// <summary>Purple.</summary>
    Purple = 7,
    /// <summary>Indexed color.</summary>
    Index = 8,
}

/// <summary>Direction of a color level change.</summary>
public enum ColorLevelChangeDirection : byte
{
    /// <summary>Up.</summary>
    Up = 0,
    /// <summary>Down.</summary>
    Down = 1,
}

/// <summary>Color Switch CC (0x33): color channels of lights.</summary>
public static class ColorSwitchCc
{
    /// <summary>Supported Get.</summary>
    public const byte SupportedGet = 0x01;
    /// <summary>Supported Report.</summary>
    public const byte SupportedReport = 0x02;
    /// <summary>Get.</summary>
    public const byte Get = 0x03;
    /// <summary>Report.</summary>
    public const byte Report = 0x04;
    /// <summary>Set.</summary>
    public const byte Set = 0x05;
    /// <summary>Start Level Change.</summary>
    public const byte StartLevelChange = 0x06;
    /// <summary>Stop Level Change.</summary>
    public const byte StopLevelChange = 0x07;

    /// <summary>The compound color keys (zwave-js <c>ColorComponentMap</c>) per component.</summary>
    public static IReadOnlyDictionary<ColorComponent, string> TableKeys { get; } = new Dictionary<ColorComponent, string>
    {
        [ColorComponent.WarmWhite] = "warmWhite",
        [ColorComponent.ColdWhite] = "coldWhite",
        [ColorComponent.Red] = "red",
        [ColorComponent.Green] = "green",
        [ColorComponent.Blue] = "blue",
        [ColorComponent.Amber] = "amber",
        [ColorComponent.Cyan] = "cyan",
        [ColorComponent.Purple] = "purple",
        [ColorComponent.Index] = "index",
    };

    /// <summary>The display name of a component as zwave-js prints it (e.g. "Warm White").</summary>
    public static string ComponentName(ColorComponent component) => component switch
    {
        ColorComponent.WarmWhite => "Warm White",
        ColorComponent.ColdWhite => "Cold White",
        _ => component.ToString(),
    };

    /// <summary>
    /// Parses a color table key: a number, a compound key ("warmWhite") or a component name ("Warm White"),
    /// or throws <see cref="ArgumentException"/>.
    /// </summary>
    public static ColorComponent KeyToComponent(string key)
    {
        if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return (ColorComponent)n;
        foreach (var (c, k) in TableKeys)
            if (k == key || ComponentName(c) == key) return c;
        throw new ArgumentException($"Invalid color key {key}!");
    }

    /// <summary>"supportedColorComponents" (internal).</summary>
    public static ValueId SupportedColorComponentsValue(byte endpoint = 0) => new(CommandClasses.ColorSwitch, endpoint, "supportedColorComponents");
    /// <summary>"supportsHexColor" (internal).</summary>
    public static ValueId SupportsHexColorValue(byte endpoint = 0) => new(CommandClasses.ColorSwitch, endpoint, "supportsHexColor");
    /// <summary>"currentColor" (compound: key → level).</summary>
    public static ValueId CurrentColorValue(byte endpoint = 0) => new(CommandClasses.ColorSwitch, endpoint, "currentColor");
    /// <summary>"targetColor" (compound: key → level).</summary>
    public static ValueId TargetColorValue(byte endpoint = 0) => new(CommandClasses.ColorSwitch, endpoint, "targetColor");
    /// <summary>"duration".</summary>
    public static ValueId DurationValue(byte endpoint = 0) => new(CommandClasses.ColorSwitch, endpoint, "duration");
    /// <summary>"hexColor" ("rrggbb").</summary>
    public static ValueId HexColorValue(byte endpoint = 0) => new(CommandClasses.ColorSwitch, endpoint, "hexColor");
    /// <summary>"currentColor" of one component.</summary>
    public static ValueId CurrentColorChannelValue(ColorComponent component, byte endpoint = 0) =>
        new(CommandClasses.ColorSwitch, endpoint, "currentColor", Cch.Key((int)component));
    /// <summary>"targetColor" of one component.</summary>
    public static ValueId TargetColorChannelValue(ColorComponent component, byte endpoint = 0) =>
        new(CommandClasses.ColorSwitch, endpoint, "targetColor", Cch.Key((int)component));

    /// <summary>Metadata of the compound "currentColor".</summary>
    public static ValueMetadata CurrentColorMetadata { get; } = new() { Kind = ValueKind.Color, Label = "Current color" };
    /// <summary>Metadata of the compound "targetColor".</summary>
    public static ValueMetadata TargetColorMetadata { get; } = new() { Kind = ValueKind.Color, Label = "Target color", Writeable = true };
    /// <summary>Metadata of "duration".</summary>
    public static ValueMetadata DurationMetadata { get; } = new() { Kind = ValueKind.Duration, Label = "Remaining duration" };
    /// <summary>Metadata of "hexColor".</summary>
    public static ValueMetadata HexColorMetadata { get; } = new() { Kind = ValueKind.String, Label = "RGB Color", Writeable = true };

    /// <summary>Metadata of "currentColor" for one component.</summary>
    public static ValueMetadata CurrentColorChannelMetadata(ColorComponent component) =>
        ValueMetadata.ReadOnlyNumber($"Current value ({ComponentName(component)})", 0, 255) with
        {
            Description = $"The current value of the {ComponentName(component)} channel.",
        };

    /// <summary>Metadata of "targetColor" for one component.</summary>
    public static ValueMetadata TargetColorChannelMetadata(ColorComponent component) =>
        ValueMetadata.Number($"Target value ({ComponentName(component)})", 0, 255) with
        {
            Description = $"The target value of the {ComponentName(component)} channel.",
        };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ColorSwitch, 3, new Dictionary<byte, CcParser>
    {
        [SupportedGet] = (_, _) => new ColorSwitchSupportedGet(),
        [SupportedReport] = ColorSwitchSupportedReport.Parse,
        [Get] = ColorSwitchGet.Parse,
        [Report] = ColorSwitchReport.Parse,
        [Set] = ColorSwitchSet.Parse,
        [StartLevelChange] = ColorSwitchStartLevelChange.Parse,
        [StopLevelChange] = ColorSwitchStopLevelChange.Parse,
    })
    {
        Interviewer = new Interview(),
        SetValue = SetValueImpl,
        PollValue = id => id.Property is "currentColor" or "targetColor" or "duration" && id.KeyAsInt() is { } key
            ? new ColorSwitchGet((ColorComponent)key)
            : null,
        // zwave-js updates the current color itself after a set (updateCurrentColor); per channel that is the same
        // as treating the target channel as a split-state target.
        CurrentValueFor = id => id.Property == "targetColor" && id.KeyAsInt() is { } key
            ? CurrentColorChannelValue((ColorComponent)key, id.Endpoint)
            : null,
    };

    private static CommandClass? SetValueImpl(ValueId id, object? value, ValueSetOptions options)
    {
        var duration = options.TransitionDuration;
        switch (id.Property)
        {
            case "targetColor" when id.PropertyKey is not null:
                if (id.KeyAsInt() is not { } key) throw new ArgumentException($"Unsupported property key {id.PropertyKey} for targetColor.");
                return new ColorSwitchSet([new((ColorComponent)key, Cch.ToInt(value))], duration);
            case "targetColor":
            {
                var table = ReadColorTable(value);
                // zwave-js strips unsupported components using the stored supportedColorComponents; the setter has no
                // value access here, so every given component is sent. Nothing to send: nothing to do.
                return table.Count == 0 ? null : new ColorSwitchSet(table, duration);
            }
            case "hexColor":
                if (value is not string hex) throw new ArgumentException($"Expected a string, got {value?.GetType().Name ?? "null"}.");
                return ColorSwitchSet.FromHex(hex, duration);
            default:
                return null;
        }
    }

    /// <summary>Reads a compound color object (compound keys such as "red" → number).</summary>
    private static List<KeyValuePair<ColorComponent, int>> ReadColorTable(object? value)
    {
        IEnumerable<KeyValuePair<string, object?>> entries = value switch
        {
            IEnumerable<KeyValuePair<string, object?>> e => e,
            IEnumerable<KeyValuePair<string, int>> e => e.Select(kv => new KeyValuePair<string, object?>(kv.Key, kv.Value)),
            IEnumerable<KeyValuePair<string, double>> e => e.Select(kv => new KeyValuePair<string, object?>(kv.Key, kv.Value)),
            IDictionary d => d.Cast<DictionaryEntry>().Select(de => new KeyValuePair<string, object?>(de.Key.ToString() ?? "", de.Value)),
            _ => throw new ArgumentException("\"targetColor\" must be set to an object which specifies each color channel"),
        };
        var list = new List<KeyValuePair<ColorComponent, int>>();
        foreach (var (k, v) in entries)
        {
            var component = TableKeys.FirstOrDefault(t => t.Value == k);
            if (component.Value is null) throw new ArgumentException("\"targetColor\" must be set to an object which specifies each color channel");
            list.Add(new(component.Key, Cch.ToInt(v)));
        }
        return list;
    }

    /// <summary>Reads the stored supported components (numbers).</summary>
    private static List<int> ReadComponents(object? value)
    {
        var ret = new List<int>();
        if (value is IEnumerable e)
            foreach (var o in e)
                if (o is not null) ret.Add(Cch.ToInt(o));
        return ret;
    }

    private sealed class Interview : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying supported colors...");
            var resp = await ctx.GetAsync(new ColorSwitchSupportedGet(), ct).ConfigureAwait(false);
            if (resp.IsFailure)
            {
                ctx.Log("Querying supported colors timed out, skipping interview...");
                return Result.Success();
            }
            var supported = resp.Value!.SupportedColorComponents;
            ctx.Log($"received supported colors: {string.Join(", ", supported.Select(ComponentName))}");

            var ep = ctx.EndpointIndex;
            foreach (var color in supported)
            {
                ctx.SetMetadata(CurrentColorChannelValue(color, ep), CurrentColorChannelMetadata(color));
                ctx.SetMetadata(TargetColorChannelValue(color, ep), TargetColorChannelMetadata(color));
            }
            ctx.SetMetadata(CurrentColorValue(ep), CurrentColorMetadata);
            ctx.SetMetadata(TargetColorValue(ep), TargetColorMetadata);

            var supportsHex = new[] { ColorComponent.Red, ColorComponent.Green, ColorComponent.Blue }.All(supported.Contains);
            ctx.SetValue(SupportsHexColorValue(ep), supportsHex);
            if (supportsHex) ctx.SetMetadata(HexColorValue(ep), HexColorMetadata);

            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            foreach (var c in ReadComponents(ctx.GetValue(SupportedColorComponentsValue(ctx.EndpointIndex))))
            {
                // Some devices report invalid colors.
                if (c is < 0 or > (int)ColorComponent.Index) continue;
                var color = (ColorComponent)c;
                ctx.Log($"querying current color state ({ComponentName(color)})");
                var report = await ctx.GetAsync(new ColorSwitchGet(color), ct).ConfigureAwait(false);
                if (report.IsSuccess) UpdateCompoundValues(ctx, report.Value!);
            }
            return Result.Success();
        }
    }

    /// <summary>
    /// zwave-js <c>ColorSwitchCCReport.persistValues</c>: merges a channel report into the compound
    /// "currentColor" / "targetColor" values and "hexColor". Done here for the reports the interview requests;
    /// the driver must do the same for unsolicited reports (it needs read access to the stored values).
    /// </summary>
    public static void UpdateCompoundValues(ICcInterviewContext ctx, ColorSwitchReport report)
    {
        var ep = ctx.EndpointIndex;
        if (TableKeys.TryGetValue(report.ColorComponent, out var key))
        {
            ctx.SetValue(CurrentColorValue(ep), Merge(ctx.GetValue(CurrentColorValue(ep)), key, report.CurrentValue));
            if (report.TargetValue is { } target)
                ctx.SetValue(TargetColorValue(ep), Merge(ctx.GetValue(TargetColorValue(ep)), key, target));
        }
        if (ctx.GetValue(SupportsHexColorValue(ep)) is true
            && report.ColorComponent is ColorComponent.Red or ColorComponent.Green or ColorComponent.Blue)
        {
            var hex = ctx.GetValue(HexColorValue(ep)) as string ?? "000000";
            var numeric = int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) ? n : 0;
            var shift = ((int)ColorComponent.Blue - (int)report.ColorComponent) * 8;
            numeric = (numeric & ~(0xFF << shift)) | (report.CurrentValue << shift);
            ctx.SetValue(HexColorValue(ep), numeric.ToString("x6", CultureInfo.InvariantCulture));
        }
    }

    private static Dictionary<string, int> Merge(object? existing, string key, int value)
    {
        var ret = new Dictionary<string, int>();
        if (existing is IEnumerable<KeyValuePair<string, int>> e)
            foreach (var (k, v) in e) ret[k] = v;
        ret[key] = value;
        return ret;
    }
}

/// <summary>Asks for the supported color components.</summary>
public sealed class ColorSwitchSupportedGet : CcGet<ColorSwitchSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ColorSwitch;

    /// <inheritdoc/>
    public override byte Command => ColorSwitchCc.SupportedGet;
}

/// <summary>The supported color components.</summary>
/// <param name="supportedColorComponents">The components.</param>
public sealed class ColorSwitchSupportedReport(IReadOnlyList<ColorComponent> supportedColorComponents) : CommandClass
{
    /// <summary>The components.</summary>
    public IReadOnlyList<ColorComponent> SupportedColorComponents => supportedColorComponents;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ColorSwitch;

    /// <inheritdoc/>
    public override byte Command => ColorSwitchCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Bytes(BitMask.Encode(supportedColorComponents.Select(c => (int)c), 15, 0));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedColorComponents"), supportedColorComponents.Select(c => (int)c).ToArray());
    }

    internal static ColorSwitchSupportedReport Parse(CcFrame frame, CcContext context) =>
        new(BitMask.Parse(frame.Reader().ReadBytes(2), 0).Select(c => (ColorComponent)c).ToArray());
}

/// <summary>Asks for the state of one color component.</summary>
/// <param name="colorComponent">The component.</param>
public sealed class ColorSwitchGet(ColorComponent colorComponent) : CcGet<ColorSwitchReport>
{
    /// <summary>The component.</summary>
    public ColorComponent ColorComponent => colorComponent;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ColorSwitch;

    /// <inheritdoc/>
    public override byte Command => ColorSwitchCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)colorComponent);

    /// <inheritdoc/>
    protected override bool Matches(ColorSwitchReport report) => report.ColorComponent == colorComponent;

    internal static ColorSwitchGet Parse(CcFrame frame, CcContext context) => new((ColorComponent)frame.Reader().ReadByte());
}

/// <summary>The state of one color component.</summary>
/// <param name="colorComponent">The component.</param>
/// <param name="currentValue">Current level.</param>
/// <param name="targetValue">Target level (version 3).</param>
/// <param name="duration">Remaining duration (version 3).</param>
public sealed class ColorSwitchReport(ColorComponent colorComponent, byte currentValue, byte? targetValue = null, Duration? duration = null)
    : CommandClass
{
    /// <summary>The component.</summary>
    public ColorComponent ColorComponent => colorComponent;

    /// <summary>Current level.</summary>
    public byte CurrentValue => currentValue;

    /// <summary>Target level.</summary>
    public byte? TargetValue => targetValue;

    /// <summary>Remaining duration.</summary>
    public Duration? Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ColorSwitch;

    /// <inheritdoc/>
    public override byte Command => ColorSwitchCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)colorComponent).Byte(currentValue);
        if (targetValue is { } t && duration is { } d) writer.Byte(t).Byte(d.Encode());
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("currentColor", Cch.Key((int)colorComponent)), (int)currentValue,
            ColorSwitchCc.CurrentColorChannelMetadata(colorComponent));
        if (targetValue is { } t)
            yield return new ValueUpdate(Value("targetColor", Cch.Key((int)colorComponent)), (int)t,
                ColorSwitchCc.TargetColorChannelMetadata(colorComponent));
        if (duration is { } d) yield return new ValueUpdate(Value("duration"), d, ColorSwitchCc.DurationMetadata);
    }

    internal static ColorSwitchReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var component = r.ReadByte();
        if (component > (byte)ColorComponent.Index) throw new ArgumentException($"Unknown color component {component}.");
        var current = r.ReadByte();
        if (r.Remaining >= 2)
            return new ColorSwitchReport((ColorComponent)component, current, r.ReadByte(), global::CL.Zwave.Cc.Duration.ParseReport(r.ReadByte()));
        return new ColorSwitchReport((ColorComponent)component, current);
    }
}

/// <summary>Sets one or more color components.</summary>
/// <param name="colors">Components and levels (0–255), in the order they are sent.</param>
/// <param name="duration">Transition (version 2; the device default when not given).</param>
public sealed class ColorSwitchSet(IReadOnlyList<KeyValuePair<ColorComponent, int>> colors, Duration? duration = null) : CommandClass
{
    /// <summary>Components and levels.</summary>
    public IReadOnlyList<KeyValuePair<ColorComponent, int>> Colors => colors;

    /// <summary>Transition.</summary>
    public Duration? Duration => duration;

    /// <summary>A set from a "#rrggbb" or "rrggbb" string; throws <see cref="ArgumentException"/> when it is not one.</summary>
    public static ColorSwitchSet FromHex(string hex, Duration? duration = null)
    {
        var s = hex.StartsWith('#') ? hex[1..] : hex;
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            throw new ArgumentException($"{hex} is not a valid HEX color string");
        return new ColorSwitchSet(
        [
            new(ColorComponent.Red, (rgb >> 16) & 0xFF),
            new(ColorComponent.Green, (rgb >> 8) & 0xFF),
            new(ColorComponent.Blue, rgb & 0xFF),
        ], duration);
    }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ColorSwitch;

    /// <inheritdoc/>
    public override byte Command => ColorSwitchCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)(colors.Count & 0x1F));
        foreach (var (c, v) in colors) writer.Byte((byte)c).Byte((byte)Math.Clamp(v, 0, 0xFF));
        writer.Byte((duration ?? global::CL.Zwave.Cc.Duration.Default).Encode());
    }

    internal static ColorSwitchSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var count = r.ReadByte() & 0x1F;
        var colors = new List<KeyValuePair<ColorComponent, int>>();
        for (var i = 0; i < count; i++)
        {
            var c = r.ReadByte();
            var v = r.ReadByte();
            if (c <= (byte)ColorComponent.Index) colors.Add(new((ColorComponent)c, v));
        }
        return new ColorSwitchSet(colors, r.TryReadByte() is { } d ? global::CL.Zwave.Cc.Duration.ParseSet(d) : null);
    }
}

/// <summary>Starts changing the level of a color component.</summary>
/// <param name="colorComponent">The component.</param>
/// <param name="direction">Up or down.</param>
/// <param name="ignoreStartLevel">Whether to start from the current level.</param>
/// <param name="startLevel">Start level.</param>
/// <param name="duration">Duration (version 3; the device default when not given).</param>
public sealed class ColorSwitchStartLevelChange(ColorComponent colorComponent, ColorLevelChangeDirection direction, bool ignoreStartLevel,
    byte startLevel = 0, Duration? duration = null) : CommandClass
{
    /// <summary>The component.</summary>
    public ColorComponent ColorComponent => colorComponent;

    /// <summary>Up or down.</summary>
    public ColorLevelChangeDirection Direction => direction;

    /// <summary>Whether to start from the current level.</summary>
    public bool IgnoreStartLevel => ignoreStartLevel;

    /// <summary>Start level.</summary>
    public byte StartLevel => startLevel;

    /// <summary>Duration.</summary>
    public Duration? Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ColorSwitch;

    /// <inheritdoc/>
    public override byte Command => ColorSwitchCc.StartLevelChange;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer
        .Byte((byte)(((byte)direction << 6) | (ignoreStartLevel ? 0x20 : 0)))
        .Byte((byte)colorComponent)
        .Byte(startLevel)
        .Byte((duration ?? global::CL.Zwave.Cc.Duration.Default).Encode());

    internal static ColorSwitchStartLevelChange Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var control = r.ReadByte();
        var component = (ColorComponent)r.ReadByte();
        var start = r.ReadByte();
        return new ColorSwitchStartLevelChange(component, (control & 0x40) != 0 ? ColorLevelChangeDirection.Down : ColorLevelChangeDirection.Up,
            (control & 0x20) != 0, start, r.TryReadByte() is { } d ? global::CL.Zwave.Cc.Duration.ParseSet(d) : null);
    }
}

/// <summary>Stops a level change.</summary>
/// <param name="colorComponent">The component.</param>
public sealed class ColorSwitchStopLevelChange(ColorComponent colorComponent) : CommandClass
{
    /// <summary>The component.</summary>
    public ColorComponent ColorComponent => colorComponent;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ColorSwitch;

    /// <inheritdoc/>
    public override byte Command => ColorSwitchCc.StopLevelChange;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)colorComponent);

    internal static ColorSwitchStopLevelChange Parse(CcFrame frame, CcContext context) => new((ColorComponent)frame.Reader().ReadByte());
}
