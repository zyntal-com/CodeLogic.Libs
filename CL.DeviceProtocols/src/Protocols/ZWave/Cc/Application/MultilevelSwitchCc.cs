using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/MultilevelSwitchCC.ts (implemented version 4).

/// <summary>Multilevel Switch CC (0x26): dimmers, blinds and other 0–99 actuators.</summary>
public static class MultilevelSwitchCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Start Level Change.</summary>
    public const byte StartLevelChange = 0x04;
    /// <summary>Stop Level Change.</summary>
    public const byte StopLevelChange = 0x05;
    /// <summary>Supported Get (version 3).</summary>
    public const byte SupportedGet = 0x06;
    /// <summary>Supported Report (version 3).</summary>
    public const byte SupportedReport = 0x07;

    /// <summary>
    /// The level change properties of all switch types: negative motions ("down") at even, positive ones ("up") at odd
    /// indexes (zwave-js <c>multilevelSwitchTypeProperties</c>).
    /// </summary>
    public static IReadOnlyList<string> LevelChangeProperties => LevelChangePropertyArray;

    private static readonly string[] LevelChangePropertyArray =
        ["Off", "On", "Down", "Up", "Close", "Open", "CCW", "CW", "Left", "Right", "Reverse", "Forward", "Pull", "Push"];

    /// <summary>"currentValue".</summary>
    public static ValueId CurrentValue(byte endpoint = 0) => new(CommandClasses.MultilevelSwitch, endpoint, "currentValue");
    /// <summary>"targetValue".</summary>
    public static ValueId TargetValue(byte endpoint = 0) => new(CommandClasses.MultilevelSwitch, endpoint, "targetValue");
    /// <summary>"duration".</summary>
    public static ValueId DurationValue(byte endpoint = 0) => new(CommandClasses.MultilevelSwitch, endpoint, "duration");
    /// <summary>"restorePrevious" (write-only: sets the target to 0xFF).</summary>
    public static ValueId RestorePrevious(byte endpoint = 0) => new(CommandClasses.MultilevelSwitch, endpoint, "restorePrevious");
    /// <summary>"event" (stateless): the level of a Set the node sent to the controller.</summary>
    public static ValueId EventValue(byte endpoint = 0) => new(CommandClasses.MultilevelSwitch, endpoint, "event");
    /// <summary>"switchType" (internal).</summary>
    public static ValueId SwitchTypeValue(byte endpoint = 0) => new(CommandClasses.MultilevelSwitch, endpoint, "switchType");

    /// <summary>The "up" level change value of a switch type, e.g. "Up" or "Open".</summary>
    public static ValueId LevelChangeUp(MultilevelSwitchType switchType, byte endpoint = 0) =>
        new(CommandClasses.MultilevelSwitch, endpoint, Actions(switchType).Up);

    /// <summary>The "down" level change value of a switch type, e.g. "Down" or "Close".</summary>
    public static ValueId LevelChangeDown(MultilevelSwitchType switchType, byte endpoint = 0) =>
        new(CommandClasses.MultilevelSwitch, endpoint, Actions(switchType).Down);

    /// <summary>Metadata of a level change value (zwave-js <c>levelChangeUp</c> / <c>levelChangeDown</c>).</summary>
    public static ValueMetadata LevelChangeMetadata(string action) => new()
    {
        Kind = ValueKind.Boolean,
        Readable = false,
        Writeable = true,
        Label = $"Perform a level change ({action})",
        States = new Dictionary<long, string> { [1] = "Start", [0] = "Stop" },
    };

    /// <summary>The down/up action names of a switch type (zwave-js <c>multilevelSwitchTypeToActions</c>).</summary>
    public static (string Down, string Up) Actions(MultilevelSwitchType switchType) => switchType switch
    {
        MultilevelSwitchType.OffOn => ("Off", "On"),
        MultilevelSwitchType.CloseOpen => ("Close", "Open"),
        MultilevelSwitchType.CcwCw => ("CCW", "CW"),
        MultilevelSwitchType.LeftRight => ("Left", "Right"),
        MultilevelSwitchType.ReverseForward => ("Reverse", "Forward"),
        MultilevelSwitchType.PullPush => ("Pull", "Push"),
        _ => ("Down", "Up"),
    };

    /// <summary>Metadata of "currentValue".</summary>
    public static ValueMetadata CurrentValueMetadata { get; } = ValueMetadata.ReadOnlyNumber("Current value", 0, 99);

    /// <summary>Metadata of "targetValue".</summary>
    public static ValueMetadata TargetValueMetadata { get; } = ValueMetadata.Number("Target value", 0, 99);

    /// <summary>Metadata of "restorePrevious".</summary>
    public static ValueMetadata RestorePreviousMetadata { get; } = ValueMetadata.WriteOnly(ValueKind.Boolean, "Restore previous value") with
    {
        States = new Dictionary<long, string> { [1] = "Restore" },
    };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.MultilevelSwitch, 4, new Dictionary<byte, CcParser>
    {
        [Set] = MultilevelSwitchSet.Parse,
        [Get] = (_, _) => new MultilevelSwitchGet(),
        [Report] = MultilevelSwitchReport.Parse,
        [StartLevelChange] = MultilevelSwitchStartLevelChange.Parse,
        [StopLevelChange] = (_, _) => new MultilevelSwitchStopLevelChange(),
        [SupportedGet] = (_, _) => new MultilevelSwitchSupportedGet(),
        [SupportedReport] = MultilevelSwitchSupportedReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = SetValueFor,
        PollValue = id => id.Property is "currentValue" or "targetValue" or "duration" ? new MultilevelSwitchGet() : null,
        CurrentValueFor = id => id.Property is "targetValue" ? CurrentValue(id.Endpoint) : null,
        MapBasicValue = (endpoint, value) => [new ValueUpdate(CurrentValue(endpoint), value)],
    };

    private static CommandClass? SetValueFor(ValueId id, object? value, ValueSetOptions options)
    {
        var property = id.Property;
        if (property == "restorePrevious")
        {
            property = "targetValue";
            value = 255;
        }
        if (property == "targetValue")
            return new MultilevelSwitchSet(Group1Helpers.ToByte(value), options.TransitionDuration);
        var index = Array.IndexOf(LevelChangePropertyArray, property);
        if (index < 0) return null;
        if (!Cch.ToBool(value)) return new MultilevelSwitchStopLevelChange();
        // zwave-js passes the stored current value as start level; it is ignored by the device (ignoreStartLevel), so 0 is sent here.
        return new MultilevelSwitchStartLevelChange(index % 2 == 0 ? LevelChangeDirection.Down : LevelChangeDirection.Up, true, 0,
            options.TransitionDuration);
    }

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            // Reports before version 4 have no target, but the level can still be set (zwave-js creates these values automatically).
            ctx.SetMetadata(CurrentValue(ctx.EndpointIndex), CurrentValueMetadata);
            ctx.SetMetadata(TargetValue(ctx.EndpointIndex), TargetValueMetadata);
            ctx.SetMetadata(RestorePrevious(ctx.EndpointIndex), RestorePreviousMetadata);
            if (ctx.Version >= 3)
            {
                ctx.Log("requesting switch type...");
                var supported = await ctx.GetAsync(new MultilevelSwitchSupportedGet(), ct).ConfigureAwait(false);
                if (supported.IsSuccess)
                {
                    ctx.Log($"has switch type {supported.Value!.SwitchType}");
                    // zwave-js creates this metadata when it stores the Supported Report.
                    CreateLevelChangeMetadata(ctx, supported.Value.SwitchType);
                }
            }
            else
            {
                CreateLevelChangeMetadata(ctx, MultilevelSwitchType.DownUp);
            }
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        private static void CreateLevelChangeMetadata(ICcInterviewContext ctx, MultilevelSwitchType switchType)
        {
            var (down, up) = Actions(switchType);
            ctx.SetMetadata(LevelChangeUp(switchType, ctx.EndpointIndex), LevelChangeMetadata(up));
            ctx.SetMetadata(LevelChangeDown(switchType, ctx.EndpointIndex), LevelChangeMetadata(down));
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("requesting current switch state...");
            return (await ctx.GetAsync(new MultilevelSwitchGet(), ct).ConfigureAwait(false)).Ok();
        }
    }
}

/// <summary>Direction of a level change.</summary>
public enum LevelChangeDirection : byte
{
    /// <summary>Up.</summary>
    Up = 0,
    /// <summary>Down.</summary>
    Down = 1,
}

/// <summary>What a multilevel switch moves (Supported Report, version 3).</summary>
public enum MultilevelSwitchType : byte
{
    /// <summary>Not supported.</summary>
    NotSupported = 0x00,
    /// <summary>Off/On.</summary>
    OffOn = 0x01,
    /// <summary>Down/Up.</summary>
    DownUp = 0x02,
    /// <summary>Close/Open.</summary>
    CloseOpen = 0x03,
    /// <summary>Counter-clockwise/clockwise.</summary>
    CcwCw = 0x04,
    /// <summary>Left/Right.</summary>
    LeftRight = 0x05,
    /// <summary>Reverse/Forward.</summary>
    ReverseForward = 0x06,
    /// <summary>Pull/Push.</summary>
    PullPush = 0x07,
}

/// <summary>Sets the level.</summary>
/// <param name="targetValue">0–99, or 0xFF to restore the previous level.</param>
/// <param name="duration">Transition (version 2); the device default when omitted.</param>
public sealed class MultilevelSwitchSet(byte targetValue, Duration? duration = null) : CommandClass
{
    /// <summary>Target level.</summary>
    public byte TargetValue => targetValue;

    /// <summary>Transition.</summary>
    public Duration? Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSwitch;

    /// <inheritdoc/>
    public override byte Command => MultilevelSwitchCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        // zwave-js always sends the duration byte (only a device-config compat flag removes it for v1).
        writer.Byte(targetValue);
        if (!context.LeavesOut(this, 2)) writer.Byte((duration ?? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.Default).Encode());
    }

    /// <inheritdoc/>
    /// <remarks>A node that sends a Set does not report its own level, so it is an event (zwave-js <c>handleMultilevelSwitchCommand</c>).</remarks>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("event"), (int)targetValue,
            ValueMetadata.ReadOnlyNumber("Event value", 0, 255) with { Stateless = true }, IsEvent: true);
    }

    internal static MultilevelSwitchSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var target = r.ReadByte();
        // 0xFF is the device default, the same as no duration.
        return new MultilevelSwitchSet(target, r.TryReadByte() is { } d and not 0xFF ? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseReport(d) : null);
    }
}

/// <summary>Asks for the level.</summary>
public sealed class MultilevelSwitchGet : CcGet<MultilevelSwitchReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSwitch;

    /// <inheritdoc/>
    public override byte Command => MultilevelSwitchCc.Get;
}

/// <summary>The level.</summary>
/// <param name="currentValue">Current level 0–99 (null: unknown).</param>
/// <param name="targetValue">Target of a running transition (version 4).</param>
/// <param name="duration">Remaining transition time (version 4).</param>
/// <param name="hasTarget">Whether the target and duration fields are present.</param>
public sealed class MultilevelSwitchReport(int? currentValue, int? targetValue = null, Duration? duration = null, bool hasTarget = false)
    : CommandClass
{
    // Reserved bytes are not a level: the stored value stays as it is (zwave-js parseMaybeNumber yields undefined).
    private bool _currentIsReserved;
    private bool _targetIsReserved;

    /// <summary>Current level.</summary>
    public int? CurrentValue => currentValue;

    /// <summary>Target level (null: unknown or not reported).</summary>
    public int? TargetValue => targetValue;

    /// <summary>Remaining duration.</summary>
    public Duration? Duration => duration;

    /// <summary>Whether target and duration were reported.</summary>
    public bool HasTarget => hasTarget || duration is not null;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSwitch;

    /// <inheritdoc/>
    public override byte Command => MultilevelSwitchCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(currentValue ?? 0xFE)).Byte((byte)(targetValue ?? 0xFE))
            .Byte(Group1Helpers.EncodeReport(duration ?? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.Default));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (!_currentIsReserved) yield return new ValueUpdate(Value("currentValue"), currentValue, MultilevelSwitchCc.CurrentValueMetadata);
        if (!HasTarget) yield break;
        if (!_targetIsReserved) yield return new ValueUpdate(Value("targetValue"), targetValue, MultilevelSwitchCc.TargetValueMetadata);
        yield return new ValueUpdate(Value("duration"), duration, new ValueMetadata { Kind = ValueKind.Duration, Label = "Remaining duration" });
    }

    /// <summary>
    /// The values, with access to stored values (zwave-js <c>persistValues</c>): on an endpoint with Window Covering CC the
    /// report describes the covering, so it is stored as the values of its first parameter that has a position (or its
    /// first parameter) instead.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        ArgumentNullException.ThrowIfNull(storedValue);
        if (Group1Helpers.IntList(storedValue(Specialized.WindowCoveringCc.SupportedParameters(EndpointIndex))) is not { Count: > 0 } parameters)
            return GetValues();
        // Odd parameters support a position.
        var parameter = parameters.Where(p => p % 2 == 1).Cast<int?>().FirstOrDefault() ?? parameters[0];
        return GetValues().Select(v => new ValueUpdate(v.Id.Property switch
        {
            "currentValue" => Specialized.WindowCoveringCc.CurrentValue(parameter, EndpointIndex),
            "targetValue" => Specialized.WindowCoveringCc.TargetValue(parameter, EndpointIndex),
            _ => Specialized.WindowCoveringCc.DurationValue(parameter, EndpointIndex),
        }, v.Value));
    }

    internal static MultilevelSwitchReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var current = r.ReadByte();
        if (r.Remaining < 2)
            return new MultilevelSwitchReport(CcEncoding.ParseLevel(current) as int?) { _currentIsReserved = IsReserved(current) };
        var target = r.ReadByte();
        return new MultilevelSwitchReport(CcEncoding.ParseLevel(current) as int?, CcEncoding.ParseLevel(target) as int?,
            global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseReport(r.ReadByte()), true)
        {
            _currentIsReserved = IsReserved(current),
            _targetIsReserved = IsReserved(target),
        };

        static bool IsReserved(byte b) => b is > 99 and < 0xFE;
    }
}

/// <summary>Starts changing the level until stopped.</summary>
/// <param name="direction">Up or down.</param>
/// <param name="ignoreStartLevel">Start from the current level instead of <paramref name="startLevel"/>.</param>
/// <param name="startLevel">Level to start from.</param>
/// <param name="duration">Time for a full 0–99 change (version 2); the device default when omitted.</param>
public sealed class MultilevelSwitchStartLevelChange(LevelChangeDirection direction, bool ignoreStartLevel, byte startLevel = 0,
    Duration? duration = null) : CommandClass
{
    /// <summary>Direction.</summary>
    public LevelChangeDirection Direction => direction;

    /// <summary>Whether the start level is ignored.</summary>
    public bool IgnoreStartLevel => ignoreStartLevel;

    /// <summary>Start level.</summary>
    public byte StartLevel => startLevel;

    /// <summary>Duration.</summary>
    public Duration? Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSwitch;

    /// <inheritdoc/>
    public override byte Command => MultilevelSwitchCc.StartLevelChange;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)(((byte)direction << 6) | (ignoreStartLevel ? 0b0010_0000 : 0))).Byte(startLevel);
        if (!context.LeavesOut(this, 2)) writer.Byte((duration ?? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.Default).Encode());
    }

    internal static MultilevelSwitchStartLevelChange Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var control = r.ReadByte();
        var start = r.ReadByte();
        return new MultilevelSwitchStartLevelChange((control & 0b0100_0000) != 0 ? LevelChangeDirection.Down : LevelChangeDirection.Up,
            (control & 0b0010_0000) != 0, start, r.TryReadByte() is { } d ? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseSet(d) : null);
    }
}

/// <summary>Stops a level change.</summary>
public sealed class MultilevelSwitchStopLevelChange : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSwitch;

    /// <inheritdoc/>
    public override byte Command => MultilevelSwitchCc.StopLevelChange;
}

/// <summary>Asks for the switch type (version 3).</summary>
public sealed class MultilevelSwitchSupportedGet : CcGet<MultilevelSwitchSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSwitch;

    /// <inheritdoc/>
    public override byte Command => MultilevelSwitchCc.SupportedGet;
}

/// <summary>The switch type (version 3).</summary>
/// <param name="switchType">The primary switch type.</param>
public sealed class MultilevelSwitchSupportedReport(MultilevelSwitchType switchType) : CommandClass
{
    /// <summary>The switch type.</summary>
    public MultilevelSwitchType SwitchType => switchType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSwitch;

    /// <inheritdoc/>
    public override byte Command => MultilevelSwitchCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)((byte)switchType & 0b11111));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("switchType"), (int)switchType);
    }

    internal static MultilevelSwitchSupportedReport Parse(CcFrame frame, CcContext context) =>
        new((MultilevelSwitchType)(frame.Reader().ReadByte() & 0b11111));
}
