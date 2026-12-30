using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/WindowCoveringCC.ts (implemented version 1).

/// <summary>Window Covering CC (0x6A): position and movement of covering parameters (blinds, slats, shades).</summary>
public static class WindowCoveringCc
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

    /// <summary>Parameter names (zwave-js <c>WindowCoveringParameter</c>), indexed by parameter number.</summary>
    public static IReadOnlyList<string> ParameterNames { get; } =
    [
        "Outbound Left (no position)", "Outbound Left", "Outbound Right (no position)", "Outbound Right",
        "Inbound Left (no position)", "Inbound Left", "Inbound Right (no position)", "Inbound Right",
        "Inbound Left/Right (no position)", "Inbound Left/Right", "Vertical Slats Angle (no position)", "Vertical Slats Angle",
        "Outbound Bottom (no position)", "Outbound Bottom", "Outbound Top (no position)", "Outbound Top",
        "Inbound Bottom (no position)", "Inbound Bottom", "Inbound Top (no position)", "Inbound Top",
        "Inbound Top/Bottom (no position)", "Inbound Top/Bottom", "Horizontal Slats Angle (no position)", "Horizontal Slats Angle",
    ];

    /// <summary>The name of a parameter (zwave-js <c>getEnumMemberName</c>).</summary>
    public static string ParameterName(int parameter) =>
        parameter >= 0 && parameter < ParameterNames.Count ? ParameterNames[parameter] : $"unknown ({parameter})";

    /// <summary>Whether a parameter has position support (odd parameter numbers).</summary>
    public static bool HasPosition(int parameter) => parameter % 2 == 1;

    /// <summary>"supportedParameters" (internal).</summary>
    public static ValueId SupportedParameters(byte endpoint = 0) => new(CommandClasses.WindowCovering, endpoint, "supportedParameters");
    /// <summary>"currentValue" of a parameter.</summary>
    public static ValueId CurrentValue(int parameter, byte endpoint = 0) => new(CommandClasses.WindowCovering, endpoint, "currentValue", Cch.Key(parameter));
    /// <summary>"targetValue" of a parameter.</summary>
    public static ValueId TargetValue(int parameter, byte endpoint = 0) => new(CommandClasses.WindowCovering, endpoint, "targetValue", Cch.Key(parameter));
    /// <summary>"duration" of a parameter.</summary>
    public static ValueId DurationValue(int parameter, byte endpoint = 0) => new(CommandClasses.WindowCovering, endpoint, "duration", Cch.Key(parameter));
    /// <summary>"levelChangeUp" of a parameter.</summary>
    public static ValueId LevelChangeUp(int parameter, byte endpoint = 0) => new(CommandClasses.WindowCovering, endpoint, "levelChangeUp", Cch.Key(parameter));
    /// <summary>"levelChangeDown" of a parameter.</summary>
    public static ValueId LevelChangeDown(int parameter, byte endpoint = 0) => new(CommandClasses.WindowCovering, endpoint, "levelChangeDown", Cch.Key(parameter));

    /// <summary>Level states of a parameter (zwave-js <c>windowCoveringParameterToMetadataStates</c>).</summary>
    public static IReadOnlyDictionary<long, string> MetadataStates(int parameter) => parameter switch
    {
        10 or 11 => new Dictionary<long, string> { [0] = "Closed (right inside)", [50] = "Open", [99] = "Closed (left inside)" },
        22 or 23 => new Dictionary<long, string> { [0] = "Closed (up inside)", [50] = "Open", [99] = "Closed (down inside)" },
        _ => new Dictionary<long, string> { [0] = "Closed", [99] = "Open" },
    };

    /// <summary>Label of a level change value (zwave-js <c>windowCoveringParameterToLevelChangeLabel</c>).</summary>
    public static string LevelChangeLabel(int parameter, LevelChangeDirection direction) => parameter switch
    {
        10 or 11 => $"Change tilt ({(direction == LevelChangeDirection.Up ? "left inside" : "right inside")})",
        22 or 23 => $"Change tilt ({(direction == LevelChangeDirection.Up ? "down inside" : "up inside")})",
        _ => direction == LevelChangeDirection.Up ? "Open" : "Close",
    };

    private static readonly IReadOnlyDictionary<long, string> StartStop = new Dictionary<long, string> { [1] = "Start", [0] = "Stop" };

    /// <summary>Metadata of "currentValue" for a parameter.</summary>
    public static ValueMetadata CurrentValueMetadata(int parameter) =>
        ValueMetadata.ReadOnlyNumber($"Current value - {ParameterName(parameter)}", 0, 99) with { States = MetadataStates(parameter) };

    /// <summary>Metadata of "targetValue" for a parameter (writeable only with position support).</summary>
    public static ValueMetadata TargetValueMetadata(int parameter) =>
        ValueMetadata.Number($"Target value - {ParameterName(parameter)}", 0, 99) with 
        {
            Writeable = HasPosition(parameter),
            AllowManualEntry = HasPosition(parameter),
            States = MetadataStates(parameter),
        };

    /// <summary>Metadata of "duration" for a parameter.</summary>
    public static ValueMetadata DurationMetadata(int parameter) =>
        new() { Kind = ValueKind.Duration, Label = $"Remaining duration - {ParameterName(parameter)}" };

    /// <summary>Metadata of "levelChangeUp" / "levelChangeDown" for a parameter.</summary>
    public static ValueMetadata LevelChangeMetadata(int parameter, LevelChangeDirection direction) =>
        ValueMetadata.WriteOnly(ValueKind.Boolean, $"{LevelChangeLabel(parameter, direction)} - {ParameterName(parameter)}") with { States = StartStop };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.WindowCovering, 1, new Dictionary<byte, CcParser>
    {
        [SupportedGet] = (_, _) => new WindowCoveringSupportedGet(),
        [SupportedReport] = WindowCoveringSupportedReport.Parse,
        [Get] = WindowCoveringGet.Parse,
        [Report] = WindowCoveringReport.Parse,
        [Set] = WindowCoveringSet.Parse,
        [StartLevelChange] = WindowCoveringStartLevelChange.Parse,
        [StopLevelChange] = WindowCoveringStopLevelChange.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, options) =>
        {
            switch (id.Property)
            {
                case "targetValue":
                    if (id.KeyAsInt() is not { } parameter || !HasPosition(parameter))
                        throw new ArgumentException($"Window Covering targetValue has no writeable property key {id.PropertyKey ?? "null"}.");
                    return new WindowCoveringSet([new WindowCoveringTarget(Parameter(id), Sg1.ToByte(value, "Window Covering targetValue"))], options.TransitionDuration);
                case "levelChangeUp" or "levelChangeDown":
                    var p = Parameter(id);
                    return Cch.ToBool(value)
                        ? new WindowCoveringStartLevelChange(p, id.Property == "levelChangeUp" ? LevelChangeDirection.Up : LevelChangeDirection.Down, options.TransitionDuration)
                        : new WindowCoveringStopLevelChange(p);
                default:
                    return null;
            }
        },
        PollValue = id => id.Property is "currentValue" or "targetValue" or "duration"
            ? new WindowCoveringGet(Parameter(id))
            : null,
        CurrentValueFor = id => id.Property == "targetValue" && id.KeyAsInt() is { } p ? CurrentValue(p, id.Endpoint) : null,
    };

    private static int Parameter(ValueId id) => id.KeyAsInt() is { } p && p >= 0 && p < ParameterNames.Count
        ? p
        : throw new ArgumentException($"Window Covering {id.Property} needs a parameter as property key, got {id.PropertyKey ?? "null"}.");

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying supported window covering parameters...");
            var supported = await ctx.GetAsync(new WindowCoveringSupportedGet(), ct).ConfigureAwait(false);
            if (supported.IsSuccess && supported.Value!.SupportedParameters.Count > 0)
            {
                var parameters = supported.Value.SupportedParameters;
                ctx.Log($"supported window covering parameters: {string.Join(", ", parameters.Select(ParameterName))}");
                var ep = ctx.EndpointIndex;
                foreach (var p in parameters)
                {
                    ctx.SetMetadata(CurrentValue(p, ep), CurrentValueMetadata(p));
                    ctx.SetMetadata(TargetValue(p, ep), TargetValueMetadata(p));
                    ctx.SetMetadata(DurationValue(p, ep), DurationMetadata(p));
                    ctx.SetMetadata(LevelChangeUp(p, ep), LevelChangeMetadata(p, LevelChangeDirection.Up));
                    ctx.SetMetadata(LevelChangeDown(p, ep), LevelChangeMetadata(p, LevelChangeDirection.Down));
                }
                await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
            }
            return Result.Success();
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var parameters = ctx.GetValue(SupportedParameters(ctx.EndpointIndex)) as IReadOnlyList<int> ?? [];
            // Only parameters with position support can be queried.
            foreach (var p in parameters.Where(HasPosition))
            {
                ctx.Log($"querying position for parameter {ParameterName(p)}...");
                await ctx.GetAsync(new WindowCoveringGet(p), ct).ConfigureAwait(false);
            }
            return Result.Success();
        }
    }
}

/// <summary>Asks for the supported parameters.</summary>
public sealed class WindowCoveringSupportedGet : CcGet<WindowCoveringSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WindowCovering;

    /// <inheritdoc/>
    public override byte Command => WindowCoveringCc.SupportedGet;
}

/// <summary>The supported parameters.</summary>
/// <param name="supportedParameters">Parameter numbers (see <see cref="WindowCoveringCc.ParameterNames"/>).</param>
public sealed class WindowCoveringSupportedReport(IReadOnlyList<int> supportedParameters) : CommandClass
{
    /// <summary>Supported parameters.</summary>
    public IReadOnlyList<int> SupportedParameters => supportedParameters;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WindowCovering;

    /// <inheritdoc/>
    public override byte Command => WindowCoveringCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var max = supportedParameters.Count == 0 ? 0 : supportedParameters.Max();
        var mask = BitMask.Encode(supportedParameters, max, 0);
        var length = Math.Min(mask.Length, 15);
        writer.Byte((byte)length).Bytes(mask.AsSpan(0, length));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedParameters"), supportedParameters);
    }

    internal static WindowCoveringSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var count = r.ReadByte() & 0b1111;
        return new WindowCoveringSupportedReport(BitMask.Parse(r.ReadBytes(count), 0));
    }
}

/// <summary>Asks for the position of one parameter.</summary>
/// <param name="parameter">The parameter.</param>
public sealed class WindowCoveringGet(int parameter) : CcGet<WindowCoveringReport>
{
    /// <summary>The parameter.</summary>
    public int Parameter => parameter;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WindowCovering;

    /// <inheritdoc/>
    public override byte Command => WindowCoveringCc.Get;

    /// <inheritdoc/>
    protected override bool Matches(WindowCoveringReport report) => report.Parameter == parameter;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)parameter);

    internal static WindowCoveringGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>The position of one parameter.</summary>
/// <param name="parameter">The parameter.</param>
/// <param name="currentValue">Current level (0–99).</param>
/// <param name="targetValue">Target level (0–99).</param>
/// <param name="duration">Remaining transition time.</param>
public sealed class WindowCoveringReport(int parameter, byte currentValue, byte targetValue, Duration duration) : CommandClass
{
    /// <summary>The parameter.</summary>
    public int Parameter => parameter;

    /// <summary>Current level.</summary>
    public byte CurrentValue => currentValue;

    /// <summary>Target level.</summary>
    public byte TargetValue => targetValue;

    /// <summary>Remaining duration.</summary>
    public Duration Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WindowCovering;

    /// <inheritdoc/>
    public override byte Command => WindowCoveringCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)parameter).Byte(currentValue).Byte(targetValue).Byte(Sg1.EncodeReport(duration));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var key = Cch.Key(parameter);
        yield return new ValueUpdate(Value("currentValue", key), (int)currentValue, WindowCoveringCc.CurrentValueMetadata(parameter));
        yield return new ValueUpdate(Value("targetValue", key), (int)targetValue, WindowCoveringCc.TargetValueMetadata(parameter));
        yield return new ValueUpdate(Value("duration", key), duration, WindowCoveringCc.DurationMetadata(parameter));
    }

    internal static WindowCoveringReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var parameter = r.ReadByte();
        if (parameter >= WindowCoveringCc.ParameterNames.Count) throw new ArgumentException($"Unknown Window Covering parameter {parameter}.");
        var current = r.ReadByte();
        var target = r.ReadByte();
        if (current > 99 || target > 99) throw new ArgumentException("Window Covering levels must be 0-99.");
        return new WindowCoveringReport(parameter, current, target, global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseReport(r.ReadByte()));
    }
}

/// <summary>A target level for one parameter.</summary>
/// <param name="Parameter">The parameter.</param>
/// <param name="Value">The level (0–99).</param>
public readonly record struct WindowCoveringTarget(int Parameter, byte Value);

/// <summary>Moves one or more parameters to a level.</summary>
/// <param name="targetValues">Targets (up to 31).</param>
/// <param name="duration">Transition (default: device default).</param>
public sealed class WindowCoveringSet(IReadOnlyList<WindowCoveringTarget> targetValues, Duration? duration = null) : CommandClass
{
    /// <summary>Targets.</summary>
    public IReadOnlyList<WindowCoveringTarget> TargetValues => targetValues;

    /// <summary>Transition.</summary>
    public Duration? Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WindowCovering;

    /// <inheritdoc/>
    public override byte Command => WindowCoveringCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var count = targetValues.Count & 0b11111;
        writer.Byte((byte)count);
        for (var i = 0; i < count; i++) writer.Byte((byte)targetValues[i].Parameter).Byte(targetValues[i].Value);
        writer.Byte((duration ?? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.Default).Encode());
    }

    internal static WindowCoveringSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var count = r.ReadByte() & 0b11111;
        var targets = new List<WindowCoveringTarget>(count);
        for (var i = 0; i < count; i++) targets.Add(new WindowCoveringTarget(r.ReadByte(), r.ReadByte()));
        return new WindowCoveringSet(targets, r.TryReadByte() is { } d ? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseSet(d) : null);
    }
}

/// <summary>Starts moving a parameter.</summary>
/// <param name="parameter">The parameter.</param>
/// <param name="direction">Up raises the level, down lowers it.</param>
/// <param name="duration">Transition (default: device default).</param>
public sealed class WindowCoveringStartLevelChange(int parameter, LevelChangeDirection direction, Duration? duration = null) : CommandClass
{
    /// <summary>The parameter.</summary>
    public int Parameter => parameter;

    /// <summary>The direction.</summary>
    public LevelChangeDirection Direction => direction;

    /// <summary>Transition.</summary>
    public Duration? Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WindowCovering;

    /// <inheritdoc/>
    public override byte Command => WindowCoveringCc.StartLevelChange;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(direction == LevelChangeDirection.Down ? (byte)0b0100_0000 : (byte)0)
            .Byte((byte)parameter)
            .Byte((duration ?? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.Default).Encode());

    internal static WindowCoveringStartLevelChange Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var direction = (r.ReadByte() & 0b0100_0000) != 0 ? LevelChangeDirection.Down : LevelChangeDirection.Up;
        var parameter = r.ReadByte();
        return new WindowCoveringStartLevelChange(parameter, direction, r.TryReadByte() is { } d ? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseSet(d) : null);
    }
}

/// <summary>Stops moving a parameter.</summary>
/// <param name="parameter">The parameter.</param>
public sealed class WindowCoveringStopLevelChange(int parameter) : CommandClass
{
    /// <summary>The parameter.</summary>
    public int Parameter => parameter;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WindowCovering;

    /// <inheritdoc/>
    public override byte Command => WindowCoveringCc.StopLevelChange;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)parameter);

    internal static WindowCoveringStopLevelChange Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}
