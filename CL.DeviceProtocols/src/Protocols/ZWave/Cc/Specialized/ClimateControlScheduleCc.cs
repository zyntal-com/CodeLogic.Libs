using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/ClimateControlScheduleCC.ts (implemented version 1).

/// <summary>Climate Control Schedule CC (0x46): weekly setback schedules and overrides (deprecated by the spec).</summary>
/// <remarks>zwave-js has no interview, set-value or poll implementation for this CC.</remarks>
public static class ClimateControlScheduleCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Changed Get.</summary>
    public const byte ChangedGet = 0x04;
    /// <summary>Changed Report.</summary>
    public const byte ChangedReport = 0x05;
    /// <summary>Override Set.</summary>
    public const byte OverrideSet = 0x06;
    /// <summary>Override Get.</summary>
    public const byte OverrideGet = 0x07;
    /// <summary>Override Report.</summary>
    public const byte OverrideReport = 0x08;

    /// <summary>Weekday names as zwave-js <c>Weekday</c>.</summary>
    public static IReadOnlyDictionary<int, string> WeekdayNames { get; } = new Dictionary<int, string>
    {
        [0] = "Unknown",
        [1] = "Monday",
        [2] = "Tuesday",
        [3] = "Wednesday",
        [4] = "Thursday",
        [5] = "Friday",
        [6] = "Saturday",
        [7] = "Sunday",
    };

    /// <summary>Override type names as zwave-js <c>ScheduleOverrideType</c>.</summary>
    public static IReadOnlyDictionary<int, string> OverrideTypeNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "None",
        [0x01] = "Temporary",
        [0x02] = "Permanent",
    };

    /// <summary>"overrideType".</summary>
    public static ValueId OverrideType(byte endpoint = 0) => new(CommandClasses.ClimateControlSchedule, endpoint, "overrideType");
    /// <summary>"overrideState": the offset in Kelvin, or the name of a special state.</summary>
    public static ValueId OverrideState(byte endpoint = 0) => new(CommandClasses.ClimateControlSchedule, endpoint, "overrideState");
    /// <summary>"schedule" for a weekday (1 = Monday ... 7 = Sunday): the list of <see cref="Switchpoint"/>s.</summary>
    public static ValueId Schedule(int weekday, byte endpoint = 0) => new(CommandClasses.ClimateControlSchedule, endpoint, "schedule", Cch.Key(weekday));

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ClimateControlSchedule, 1, new Dictionary<byte, CcParser>
    {
        [Set] = ClimateControlScheduleSet.Parse,
        [Get] = ClimateControlScheduleGet.Parse,
        [Report] = ClimateControlScheduleReport.Parse,
        [ChangedGet] = (_, _) => new ClimateControlScheduleChangedGet(),
        [ChangedReport] = ClimateControlScheduleChangedReport.Parse,
        [OverrideSet] = ClimateControlScheduleOverrideSet.Parse,
        [OverrideGet] = (_, _) => new ClimateControlScheduleOverrideGet(),
        [OverrideReport] = ClimateControlScheduleOverrideReport.Parse,
    });

    /// <summary>Reads the 9 switchpoints of a schedule and drops the unused ones.</summary>
    internal static List<Switchpoint> ReadSchedule(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 28) throw new PayloadTooShortException(28, payload.Length);
        List<Switchpoint> ret = [];
        for (var i = 0; i < 9; i++)
        {
            var sp = Switchpoint.Decode(payload.Slice(1 + 3 * i, 3));
            if (sp.State?.Special != SetbackSpecialState.Unused) ret.Add(sp);
        }
        return ret;
    }

    /// <summary>Writes the weekday and exactly 9 switchpoints, padding with unused ones.</summary>
    internal static void WriteSchedule(PayloadWriter writer, byte weekday, IReadOnlyList<Switchpoint> points)
    {
        writer.Byte((byte)(weekday & 0x07));
        for (var i = 0; i < 9; i++)
            (i < points.Count ? points[i] : new Switchpoint(0, 0, SetbackState.FromSpecial(SetbackSpecialState.Unused))).Encode(writer);
    }
}

/// <summary>A switchpoint of a schedule.</summary>
/// <remarks>Ported from zwave-js <c>Switchpoint</c> with <c>encodeSwitchpoint</c> / <c>decodeSwitchpoint</c>.</remarks>
/// <param name="Hour">Hour (0-23).</param>
/// <param name="Minute">Minute (0-59).</param>
/// <param name="State">The setback state (null when the device sent an unknown special state).</param>
public sealed record Switchpoint(byte Hour, byte Minute, SetbackState? State)
{
    /// <summary>Decodes 3 bytes.</summary>
    public static Switchpoint Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3) throw new PayloadTooShortException(3, data.Length);
        return new Switchpoint((byte)(data[0] & 0x1F), (byte)(data[1] & 0x3F), SetbackState.Decode(data[2]));
    }

    /// <summary>Encodes 3 bytes; throws <see cref="ArgumentException"/> when <see cref="State"/> is null.</summary>
    public void Encode(PayloadWriter writer)
    {
        if (State is not { } state) throw new ArgumentException("The given Switchpoint is not valid!");
        writer.Byte((byte)(Hour & 0x1F)).Byte((byte)(Minute & 0x3F)).Byte(state.Encode());
    }
}

/// <summary>Sets the schedule of a weekday.</summary>
/// <param name="weekday">The weekday (1 = Monday ... 7 = Sunday).</param>
/// <param name="switchPoints">Up to 9 switchpoints (more are dropped).</param>
public sealed class ClimateControlScheduleSet(byte weekday, IReadOnlyList<Switchpoint> switchPoints) : CommandClass
{
    /// <summary>The weekday.</summary>
    public byte Weekday => weekday;

    /// <summary>The switchpoints.</summary>
    public IReadOnlyList<Switchpoint> SwitchPoints => switchPoints;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ClimateControlSchedule;

    /// <inheritdoc/>
    public override byte Command => ClimateControlScheduleCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        ClimateControlScheduleCc.WriteSchedule(writer, weekday, switchPoints);

    internal static ClimateControlScheduleSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        var points = ClimateControlScheduleCc.ReadSchedule(p);
        return new ClimateControlScheduleSet((byte)(p[0] & 0x07), points);
    }
}

/// <summary>Asks for the schedule of a weekday.</summary>
/// <param name="weekday">The weekday.</param>
public sealed class ClimateControlScheduleGet(byte weekday) : CcGet<ClimateControlScheduleReport>
{
    /// <summary>The weekday.</summary>
    public byte Weekday => weekday;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ClimateControlSchedule;

    /// <inheritdoc/>
    public override byte Command => ClimateControlScheduleCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(weekday & 0x07));

    internal static ClimateControlScheduleGet Parse(CcFrame frame, CcContext context) => new((byte)(frame.Reader().ReadByte() & 0x07));
}

/// <summary>The schedule of a weekday.</summary>
/// <param name="weekday">The weekday.</param>
/// <param name="schedule">The used switchpoints.</param>
public sealed class ClimateControlScheduleReport(byte weekday, IReadOnlyList<Switchpoint> schedule) : CommandClass
{
    /// <summary>The weekday.</summary>
    public byte Weekday => weekday;

    /// <summary>The used switchpoints.</summary>
    public IReadOnlyList<Switchpoint> Schedule => schedule;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ClimateControlSchedule;

    /// <inheritdoc/>
    public override byte Command => ClimateControlScheduleCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        ClimateControlScheduleCc.WriteSchedule(writer, weekday, schedule);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("schedule", Cch.Key(weekday)), schedule,
            new ValueMetadata { Label = $"Schedule ({Sg2.Name(ClimateControlScheduleCc.WeekdayNames, weekday)})", Writeable = true });
    }

    internal static ClimateControlScheduleReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        var points = ClimateControlScheduleCc.ReadSchedule(p);
        return new ClimateControlScheduleReport((byte)(p[0] & 0x07), points);
    }
}

/// <summary>Asks for the schedule change counter.</summary>
public sealed class ClimateControlScheduleChangedGet : CcGet<ClimateControlScheduleChangedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ClimateControlSchedule;

    /// <inheritdoc/>
    public override byte Command => ClimateControlScheduleCc.ChangedGet;
}

/// <summary>The schedule change counter.</summary>
/// <param name="changeCounter">The counter.</param>
public sealed class ClimateControlScheduleChangedReport(byte changeCounter) : CommandClass
{
    /// <summary>The counter.</summary>
    public byte ChangeCounter => changeCounter;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ClimateControlSchedule;

    /// <inheritdoc/>
    public override byte Command => ClimateControlScheduleCc.ChangedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(changeCounter);

    internal static ClimateControlScheduleChangedReport Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>Sets the schedule override.</summary>
/// <param name="overrideType">The type (see <see cref="ClimateControlScheduleCc.OverrideTypeNames"/>).</param>
/// <param name="overrideState">The state.</param>
public sealed class ClimateControlScheduleOverrideSet(byte overrideType, SetbackState overrideState) : CommandClass
{
    /// <summary>The type.</summary>
    public byte OverrideType => overrideType;

    /// <summary>The state.</summary>
    public SetbackState OverrideState => overrideState;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ClimateControlSchedule;

    /// <inheritdoc/>
    public override byte Command => ClimateControlScheduleCc.OverrideSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(overrideType & 0x03)).Byte(overrideState.Encode());

    internal static ClimateControlScheduleOverrideSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var type = (byte)(r.ReadByte() & 0x03);
        return new ClimateControlScheduleOverrideSet(type, SetbackState.DecodeOrRaw(r.ReadByte()));
    }
}

/// <summary>Asks for the schedule override.</summary>
public sealed class ClimateControlScheduleOverrideGet : CcGet<ClimateControlScheduleOverrideReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ClimateControlSchedule;

    /// <inheritdoc/>
    public override byte Command => ClimateControlScheduleCc.OverrideGet;
}

/// <summary>The schedule override.</summary>
/// <param name="overrideType">The type.</param>
/// <param name="overrideState">The state.</param>
public sealed class ClimateControlScheduleOverrideReport(byte overrideType, SetbackState overrideState) : CommandClass
{
    /// <summary>The type.</summary>
    public byte OverrideType => overrideType;

    /// <summary>The state.</summary>
    public SetbackState OverrideState => overrideState;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ClimateControlSchedule;

    /// <inheritdoc/>
    public override byte Command => ClimateControlScheduleCc.OverrideReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(overrideType & 0x03)).Byte(overrideState.Encode());

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("overrideType"), (int)overrideType,
            ValueMetadata.Number("Override type") with { States = Sg2.States(ClimateControlScheduleCc.OverrideTypeNames) });
        yield return new ValueUpdate(Value("overrideState"), overrideState.AsValue(), ValueMetadata.Number("Override state", -12.8));
    }

    internal static ClimateControlScheduleOverrideReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var type = (byte)(r.ReadByte() & 0x03);
        return new ClimateControlScheduleOverrideReport(type, SetbackState.DecodeOrRaw(r.ReadByte()));
    }
}
