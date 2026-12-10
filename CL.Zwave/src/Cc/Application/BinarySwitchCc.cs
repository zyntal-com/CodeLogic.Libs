using CL.Zwave.Core;
using CodeLogic.Core.Results;

namespace CL.Zwave.Cc.Application;

// Ported from zwave-js cc/src/cc/BinarySwitchCC.ts (implemented version 2).

/// <summary>Binary Switch CC (0x25): on/off actuators.</summary>
public static class BinarySwitchCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;

    /// <summary>"currentValue".</summary>
    public static ValueId CurrentValue(byte endpoint = 0) => new(CommandClasses.BinarySwitch, endpoint, "currentValue");
    /// <summary>"targetValue".</summary>
    public static ValueId TargetValue(byte endpoint = 0) => new(CommandClasses.BinarySwitch, endpoint, "targetValue");
    /// <summary>"duration".</summary>
    public static ValueId DurationValue(byte endpoint = 0) => new(CommandClasses.BinarySwitch, endpoint, "duration");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.BinarySwitch, 2, new Dictionary<byte, CcParser>
    {
        [Set] = BinarySwitchSet.Parse,
        [Get] = (_, _) => new BinarySwitchGet(),
        [Report] = BinarySwitchReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("querying Binary Switch state...");
            return (await ctx.GetAsync(new BinarySwitchGet(), ct)).Ok();
        }),
        SetValue = (id, value, options) => id.Property == "targetValue" ? new BinarySwitchSet(Cch.ToBool(value), options.TransitionDuration) : null,
        PollValue = id => id.Property is "currentValue" or "targetValue" or "duration" ? new BinarySwitchGet() : null,
        CurrentValueFor = id => id.Property == "targetValue" ? CurrentValue(id.Endpoint) : null,
        MapBasicValue = (endpoint, value) => [new ValueUpdate(CurrentValue(endpoint), value > 0)],
    };
}

/// <summary>Switches on or off.</summary>
/// <param name="targetValue">On or off.</param>
/// <param name="duration">Transition (version 2).</param>
public sealed class BinarySwitchSet(bool targetValue, Duration? duration = null) : CommandClass
{
    /// <summary>On or off.</summary>
    public bool TargetValue => targetValue;

    /// <summary>Transition.</summary>
    public Duration? Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BinarySwitch;

    /// <inheritdoc/>
    public override byte Command => BinarySwitchCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(targetValue ? (byte)0xFF : (byte)0x00);
        if (duration is { } d && context.VersionFor(this) >= 2) writer.Byte(d.Encode());
    }

    internal static BinarySwitchSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var target = r.ReadByte() != 0;
        return new BinarySwitchSet(target, r.TryReadByte() is { } d ? global::CL.Zwave.Cc.Duration.ParseSet(d) : null);
    }
}

/// <summary>Asks for the state.</summary>
public sealed class BinarySwitchGet : CcGet<BinarySwitchReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BinarySwitch;

    /// <inheritdoc/>
    public override byte Command => BinarySwitchCc.Get;
}

/// <summary>The state.</summary>
/// <param name="currentValue">Current state (null: unknown).</param>
/// <param name="targetValue">Target of a running transition (version 2).</param>
/// <param name="duration">Remaining transition time (version 2).</param>
public sealed class BinarySwitchReport(bool? currentValue, bool? targetValue = null, Duration? duration = null) : CommandClass
{
    /// <summary>Current state.</summary>
    public bool? CurrentValue => currentValue;

    /// <summary>Target state.</summary>
    public bool? TargetValue => targetValue;

    /// <summary>Remaining duration.</summary>
    public Duration? Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BinarySwitch;

    /// <inheritdoc/>
    public override byte Command => BinarySwitchCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(currentValue switch { true => 0xFF, false => 0x00, null => 0xFE });
        if (targetValue is { } t && duration is { } d) writer.Byte(t ? (byte)0xFF : (byte)0x00).Byte(d.Encode());
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("currentValue"), currentValue, ValueMetadata.ReadOnlyBoolean("Current value"));
        if (targetValue is not null)
        {
            yield return new ValueUpdate(Value("targetValue"), targetValue, ValueMetadata.Boolean("Target value"));
            yield return new ValueUpdate(Value("duration"), duration, new ValueMetadata { Kind = ValueKind.Duration, Label = "Remaining duration" });
        }
    }

    internal static BinarySwitchReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var current = CcEncoding.ParseBinary(r.ReadByte());
        if (r.Remaining >= 2)
            return new BinarySwitchReport(current, CcEncoding.ParseBinary(r.ReadByte()), global::CL.Zwave.Cc.Duration.ParseReport(r.ReadByte()));
        return new BinarySwitchReport(current);
    }
}
