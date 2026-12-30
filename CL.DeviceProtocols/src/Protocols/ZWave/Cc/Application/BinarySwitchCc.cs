using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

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
        Interviewer = new Interviewer(),
        SetValue = (id, value, options) => id.Property == "targetValue" ? new BinarySwitchSet(Cch.ToBool(value), options.TransitionDuration) : null,
        PollValue = id => id.Property is "currentValue" or "targetValue" or "duration" ? new BinarySwitchGet() : null,
        CurrentValueFor = id => id.Property == "targetValue" ? CurrentValue(id.Endpoint) : null,
        MapBasicValue = (endpoint, value) => [new ValueUpdate(CurrentValue(endpoint), value > 0)],
    };

    /// <summary>Metadata of "currentValue".</summary>
    public static ValueMetadata CurrentValueMetadata { get; } = ValueMetadata.ReadOnlyBoolean("Current value");

    /// <summary>Metadata of "targetValue".</summary>
    public static ValueMetadata TargetValueMetadata { get; } = ValueMetadata.Boolean("Target value");

    private sealed class Interviewer : ICcInterviewer
    {
        public Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            // Version 1 reports have no target, but the switch can still be set (zwave-js creates the value automatically).
            ctx.SetMetadata(CurrentValue(ctx.EndpointIndex), CurrentValueMetadata);
            ctx.SetMetadata(TargetValue(ctx.EndpointIndex), TargetValueMetadata);
            return RefreshValuesAsync(ctx, ct);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying Binary Switch state...");
            return (await ctx.GetAsync(new BinarySwitchGet(), ct).ConfigureAwait(false)).Ok();
        }
    }
}

/// <summary>Switches on or off.</summary>
/// <param name="targetValue">On or off.</param>
/// <param name="duration">Transition (version 2); the device default when omitted.</param>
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
        // zwave-js always sends the duration byte (only a device-config compat flag removes it for v1).
        writer.Byte(targetValue ? (byte)0xFF : (byte)0x00);
        if (!context.LeavesOut(this, 2)) writer.Byte((duration ?? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.Default).Encode());
    }

    internal static BinarySwitchSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var target = r.ReadByte() != 0;
        return new BinarySwitchSet(target, r.TryReadByte() is { } d ? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseSet(d) : null);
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
/// <param name="targetValue">Target of a running transition (version 2; null: unknown or not reported).</param>
/// <param name="duration">Remaining transition time (version 2).</param>
/// <param name="hasTarget">Whether the target and duration fields are present, also when the target is unknown.</param>
public sealed class BinarySwitchReport(bool? currentValue, bool? targetValue = null, Duration? duration = null, bool hasTarget = false) : CommandClass
{
    // Reserved bytes are not a state: the stored value stays as it is (zwave-js parseMaybeBoolean yields undefined).
    private bool _currentIsReserved;
    private bool _targetIsReserved;

    /// <summary>Current state.</summary>
    public bool? CurrentValue => currentValue;

    /// <summary>Target state.</summary>
    public bool? TargetValue => targetValue;

    /// <summary>Remaining duration.</summary>
    public Duration? Duration => duration;

    /// <summary>Whether target and duration were reported.</summary>
    public bool HasTarget => hasTarget || targetValue is not null;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BinarySwitch;

    /// <inheritdoc/>
    public override byte Command => BinarySwitchCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(Encode(currentValue));
        if (HasTarget) writer.Byte(Encode(targetValue)).Byte(Group1Helpers.EncodeReport(duration ?? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.Default));

        static byte Encode(bool? value) => value switch { true => 0xFF, false => 0x00, null => 0xFE };
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (!_currentIsReserved) yield return new ValueUpdate(Value("currentValue"), currentValue, BinarySwitchCc.CurrentValueMetadata);
        if (!HasTarget) yield break;
        if (!_targetIsReserved) yield return new ValueUpdate(Value("targetValue"), targetValue, BinarySwitchCc.TargetValueMetadata);
        yield return new ValueUpdate(Value("duration"), duration, new ValueMetadata { Kind = ValueKind.Duration, Label = "Remaining duration" });
    }

    internal static BinarySwitchReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var current = r.ReadByte();
        if (r.Remaining < 2) return new BinarySwitchReport(CcEncoding.ParseBinary(current)) { _currentIsReserved = IsReserved(current) };
        var target = r.ReadByte();
        return new BinarySwitchReport(CcEncoding.ParseBinary(current), CcEncoding.ParseBinary(target),
            global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseReport(r.ReadByte()), hasTarget: true)
        {
            _currentIsReserved = IsReserved(current),
            _targetIsReserved = IsReserved(target),
        };

        static bool IsReserved(byte b) => b is not (0x00 or 0xFE or 0xFF);
    }
}
