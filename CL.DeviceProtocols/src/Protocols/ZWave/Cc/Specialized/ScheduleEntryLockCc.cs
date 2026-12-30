using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/ScheduleEntryLockCC.ts (implemented version 3).

/// <summary>Schedule Entry Lock CC (0x4E): time windows in which a lock's user codes are valid.</summary>
/// <remarks>
/// The CC cannot report whether scheduling is enabled for a user nor which kind of schedule is active; like zwave-js,
/// that is tracked in the internal values "userEnabled" and "scheduleKind" (see <see cref="CachedValuesAfterSet"/>).
/// </remarks>
public static class ScheduleEntryLockCc
{
    /// <summary>Enable Set.</summary>
    public const byte EnableSet = 0x01;
    /// <summary>Enable All Set.</summary>
    public const byte EnableAllSet = 0x02;
    /// <summary>Week Day Schedule Set.</summary>
    public const byte WeekDayScheduleSet = 0x03;
    /// <summary>Week Day Schedule Get.</summary>
    public const byte WeekDayScheduleGet = 0x04;
    /// <summary>Week Day Schedule Report.</summary>
    public const byte WeekDayScheduleReport = 0x05;
    /// <summary>Year Day Schedule Set.</summary>
    public const byte YearDayScheduleSet = 0x06;
    /// <summary>Year Day Schedule Get.</summary>
    public const byte YearDayScheduleGet = 0x07;
    /// <summary>Year Day Schedule Report.</summary>
    public const byte YearDayScheduleReport = 0x08;
    /// <summary>Supported Get.</summary>
    public const byte SupportedGet = 0x09;
    /// <summary>Supported Report.</summary>
    public const byte SupportedReport = 0x0A;
    /// <summary>Time Offset Get (version 2).</summary>
    public const byte TimeOffsetGet = 0x0B;
    /// <summary>Time Offset Report (version 2).</summary>
    public const byte TimeOffsetReport = 0x0C;
    /// <summary>Time Offset Set (version 2).</summary>
    public const byte TimeOffsetSet = 0x0D;
    /// <summary>Daily Repeating Schedule Get (version 3).</summary>
    public const byte DailyRepeatingScheduleGet = 0x0E;
    /// <summary>Daily Repeating Schedule Report (version 3).</summary>
    public const byte DailyRepeatingScheduleReport = 0x0F;
    /// <summary>Daily Repeating Schedule Set (version 3).</summary>
    public const byte DailyRepeatingScheduleSet = 0x10;

    /// <summary>"numWeekDaySlots" (internal).</summary>
    public static ValueId NumWeekDaySlots(byte endpoint = 0) => new(CommandClasses.ScheduleEntryLock, endpoint, "numWeekDaySlots");
    /// <summary>"numYearDaySlots" (internal).</summary>
    public static ValueId NumYearDaySlots(byte endpoint = 0) => new(CommandClasses.ScheduleEntryLock, endpoint, "numYearDaySlots");
    /// <summary>"numDailyRepeatingSlots" (internal).</summary>
    public static ValueId NumDailyRepeatingSlots(byte endpoint = 0) => new(CommandClasses.ScheduleEntryLock, endpoint, "numDailyRepeatingSlots");

    /// <summary>"userEnabled"[userId] (internal): whether scheduling is (most likely) enabled for a user.</summary>
    public static ValueId UserEnabled(int userId, byte endpoint = 0) =>
        new(CommandClasses.ScheduleEntryLock, endpoint, "userEnabled", Cch.Key(userId));

    /// <summary>"scheduleKind"[userId] (internal): the <see cref="ScheduleEntryLockScheduleKind"/> (as int, most likely) active for a user.</summary>
    public static ValueId ScheduleKind(int userId, byte endpoint = 0) =>
        new(CommandClasses.ScheduleEntryLock, endpoint, "scheduleKind", Cch.Key(userId));

    /// <summary>
    /// "schedule"[(kind &lt;&lt; 16) | (userId &lt;&lt; 8) | slotId] (internal): a cached schedule, or false for an empty slot.
    /// </summary>
    public static ValueId Schedule(ScheduleEntryLockScheduleKind kind, int userId, int slotId, byte endpoint = 0) =>
        new(CommandClasses.ScheduleEntryLock, endpoint, "schedule", Cch.Key(((int)kind << 16) | (userId << 8) | slotId));

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ScheduleEntryLock, 3, new Dictionary<byte, CcParser>
    {
        [EnableSet] = ScheduleEntryLockEnableSet.Parse,
        [EnableAllSet] = ScheduleEntryLockEnableAllSet.Parse,
        [WeekDayScheduleSet] = ScheduleEntryLockWeekDayScheduleSet.Parse,
        [WeekDayScheduleGet] = ScheduleEntryLockWeekDayScheduleGet.Parse,
        [WeekDayScheduleReport] = ScheduleEntryLockWeekDayScheduleReport.Parse,
        [YearDayScheduleSet] = ScheduleEntryLockYearDayScheduleSet.Parse,
        [YearDayScheduleGet] = ScheduleEntryLockYearDayScheduleGet.Parse,
        [YearDayScheduleReport] = ScheduleEntryLockYearDayScheduleReport.Parse,
        [SupportedGet] = (_, _) => new ScheduleEntryLockSupportedGet(),
        [SupportedReport] = ScheduleEntryLockSupportedReport.Parse,
        [TimeOffsetGet] = (_, _) => new ScheduleEntryLockTimeOffsetGet(),
        [TimeOffsetReport] = ScheduleEntryLockTimeOffsetReport.Parse,
        [TimeOffsetSet] = ScheduleEntryLockTimeOffsetSet.Parse,
        [DailyRepeatingScheduleGet] = ScheduleEntryLockDailyRepeatingScheduleGet.Parse,
        [DailyRepeatingScheduleReport] = ScheduleEntryLockDailyRepeatingScheduleReport.Parse,
        [DailyRepeatingScheduleSet] = ScheduleEntryLockDailyRepeatingScheduleSet.Parse,
    })
    {
        // zwave-js has no refreshValues, SET_VALUE or POLL_VALUE for this CC: all its values are internal.
        Interviewer = new Interviewer(),
    };

    /// <summary>
    /// The internal values zwave-js caches after a successful (or unsupervised) singlecast set: the enabled state,
    /// schedule kind and schedule of the affected user(s). Empty for other commands.
    /// </summary>
    /// <param name="sent">The command that was sent.</param>
    /// <param name="supportedUsers">
    /// Number of users (User Code CC value "supportedUsers"); needed for <see cref="ScheduleEntryLockEnableAllSet"/>.
    /// </param>
    public static IEnumerable<ValueUpdate> CachedValuesAfterSet(CommandClass sent, int supportedUsers = 0)
    {
        var ep = sent.EndpointIndex;
        switch (sent)
        {
            case ScheduleEntryLockEnableSet s:
                yield return new ValueUpdate(UserEnabled(s.UserId, ep), s.Enabled);
                break;
            case ScheduleEntryLockEnableAllSet s:
                for (var user = 1; user <= supportedUsers; user++) yield return new ValueUpdate(UserEnabled(user, ep), s.Enabled);
                break;
            case ScheduleEntryLockWeekDayScheduleSet s:
                foreach (var u in AfterScheduleSet(ScheduleEntryLockScheduleKind.WeekDay, s.UserId, s.SlotId, s.Schedule, ep)) yield return u;
                break;
            case ScheduleEntryLockYearDayScheduleSet s:
                foreach (var u in AfterScheduleSet(ScheduleEntryLockScheduleKind.YearDay, s.UserId, s.SlotId, s.Schedule, ep)) yield return u;
                break;
            case ScheduleEntryLockDailyRepeatingScheduleSet s:
                foreach (var u in AfterScheduleSet(ScheduleEntryLockScheduleKind.DailyRepeating, s.UserId, s.SlotId, s.Schedule, ep)) yield return u;
                break;
        }
    }

    private static IEnumerable<ValueUpdate> AfterScheduleSet(ScheduleEntryLockScheduleKind kind, byte userId, byte slotId, object? schedule, byte ep)
    {
        if (schedule is not null)
        {
            yield return new ValueUpdate(UserEnabled(userId, ep), true);
            yield return new ValueUpdate(ScheduleKind(userId, ep), (int)kind);
        }
        yield return new ValueUpdate(Schedule(kind, userId, slotId, ep), schedule ?? false);
    }

    /// <summary>
    /// Checks a slot number against the supported number of slots (the "num…Slots" values), as zwave-js does before
    /// a singlecast schedule set. Throws <see cref="ArgumentException"/>.
    /// </summary>
    public static void ValidateSlot(ScheduleEntryLockScheduleKind kind, int slotId, int numSlots)
    {
        if (slotId >= 1 && slotId <= numSlots) return;
        var name = kind switch
        {
            ScheduleEntryLockScheduleKind.WeekDay => "day-of-week",
            ScheduleEntryLockScheduleKind.YearDay => "day-of-year",
            ScheduleEntryLockScheduleKind.DailyRepeating => "daily repeating",
            _ => kind.ToString(),
        };
        throw new ArgumentException($"The schedule slot # must be between 1 and the number of supported {name} slots {numSlots}.");
    }

    /// <summary>
    /// The local timezone as standard and DST offsets in minutes (zwave-js <c>getDSTInfo</c>); both are equal where
    /// there is no daylight saving time.
    /// </summary>
    public static (int StandardOffset, int DstOffset) GetLocalTimezone(DateTimeOffset? now = null)
    {
        var tz = TimeZoneInfo.Local;
        var at = now ?? DateTimeOffset.UtcNow;
        var a = (int)tz.GetUtcOffset(at).TotalMinutes;
        var b = (int)tz.GetUtcOffset(at.AddMonths(6)).TotalMinutes;
        if (a == b) return (a, a);
        return (Math.Min(a, b), Math.Max(a, b));
    }

    /// <summary>Decodes the 3-byte timezone structure (zwave-js <c>parseTimezone</c>).</summary>
    internal static (int StandardOffset, int DstOffset) ParseTimezone(ref PayloadReader r)
    {
        var h = r.ReadByte();
        var minute = r.ReadByte();
        var d = r.ReadByte();
        var standard = ((h & 0x80) != 0 ? -1 : 1) * ((h & 0x7F) * 60 + minute);
        var dst = standard + ((d & 0x80) != 0 ? -1 : 1) * (d & 0x7F);
        return (standard, dst);
    }

    /// <summary>Encodes the 3-byte timezone structure (zwave-js <c>encodeTimezone</c>).</summary>
    internal static void WriteTimezone(PayloadWriter w, int standardOffset, int dstOffset)
    {
        if (Math.Abs(standardOffset) >= 24 * 60 || Math.Abs(dstOffset) >= 24 * 60)
            throw new ArgumentException("The given timezone is not valid!");
        var abs = Math.Abs(standardOffset);
        var delta = dstOffset - standardOffset;
        if (Math.Abs(delta) > 0x7F) throw new ArgumentException("The given timezone is not valid!");
        w.Byte((byte)((standardOffset < 0 ? 0x80 : 0) | ((abs / 60) & 0x7F)))
            .Byte((byte)(abs % 60))
            .Byte((byte)((delta < 0 ? 0x80 : 0) | (Math.Abs(delta) & 0x7F)));
    }

    /// <summary>A byte that is "not set" when 0xFF.</summary>
    internal static byte? Opt(byte b) => b == 0xFF ? null : b;

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("Interviewing Schedule Entry Lock...");
            ctx.Log("Querying supported number of schedule slots...");
            var slots = await ctx.GetAsync(new ScheduleEntryLockSupportedGet(), ct).ConfigureAwait(false);
            if (slots.IsSuccess)
            {
                var s = slots.Value!;
                ctx.Log($"received supported number of schedule slots:\nday of week:     {s.NumWeekDaySlots}\nday of year:     {s.NumYearDaySlots}"
                    + (s.NumDailyRepeatingSlots is { } d ? $"\ndaily repeating: {d}" : ""));
            }

            // Time Offset Set needs version 2. Nodes with Time CC v2+ get the timezone through that CC instead.
            if (ctx.Version >= 2 && (!ctx.Supports(CommandClasses.Time) || ctx.VersionOf(CommandClasses.Time) < 2))
            {
                ctx.Log("setting timezone information...");
                var (standard, dst) = GetLocalTimezone();
                var sent = await ctx.SendAsync(new ScheduleEntryLockTimeOffsetSet(standard, dst), ct).ConfigureAwait(false);
                if (sent.IsFailure) return sent;
            }
            return Result.Success();
        }
    }
}

/// <summary>Whether a schedule set command sets or erases a slot.</summary>
public enum ScheduleEntryLockSetAction : byte
{
    /// <summary>Erase the slot.</summary>
    Erase = 0,
    /// <summary>Set the slot.</summary>
    Set = 1,
}

/// <summary>Weekdays as this CC numbers them (Sunday is 0).</summary>
public enum ScheduleEntryLockWeekday : byte
{
    /// <summary>Sunday.</summary>
    Sunday = 0,
    /// <summary>Monday.</summary>
    Monday = 1,
    /// <summary>Tuesday.</summary>
    Tuesday = 2,
    /// <summary>Wednesday.</summary>
    Wednesday = 3,
    /// <summary>Thursday.</summary>
    Thursday = 4,
    /// <summary>Friday.</summary>
    Friday = 5,
    /// <summary>Saturday.</summary>
    Saturday = 6,
}

/// <summary>Kinds of schedules.</summary>
public enum ScheduleEntryLockScheduleKind : byte
{
    /// <summary>Day of week.</summary>
    WeekDay = 0,
    /// <summary>Day of year.</summary>
    YearDay = 1,
    /// <summary>Daily repeating (version 3).</summary>
    DailyRepeating = 2,
}

/// <summary>A day-of-week schedule.</summary>
/// <param name="Weekday">The weekday.</param>
/// <param name="StartHour">Start hour (0–23).</param>
/// <param name="StartMinute">Start minute (0–59).</param>
/// <param name="StopHour">Stop hour (0–23).</param>
/// <param name="StopMinute">Stop minute (0–59).</param>
public sealed record ScheduleEntryLockWeekDaySchedule(ScheduleEntryLockWeekday Weekday, byte StartHour, byte StartMinute, byte StopHour, byte StopMinute)
{
    /// <summary>Throws <see cref="ArgumentException"/> unless the stop time is after the start time (as zwave-js checks).</summary>
    public void Validate()
    {
        if (StopHour < StartHour || (StopHour == StartHour && StopMinute <= StartMinute))
            throw new ArgumentException("The stop time must be after the start time.");
    }
}

/// <summary>A day-of-year schedule. Years are 0–99 within the century, as on the wire.</summary>
/// <param name="StartYear">Start year (0–99).</param>
/// <param name="StartMonth">Start month (1–12).</param>
/// <param name="StartDay">Start day (1–31).</param>
/// <param name="StartHour">Start hour (0–23).</param>
/// <param name="StartMinute">Start minute (0–59).</param>
/// <param name="StopYear">Stop year (0–99).</param>
/// <param name="StopMonth">Stop month (1–12).</param>
/// <param name="StopDay">Stop day (1–31).</param>
/// <param name="StopHour">Stop hour (0–23).</param>
/// <param name="StopMinute">Stop minute (0–59).</param>
public sealed record ScheduleEntryLockYearDaySchedule(byte StartYear, byte StartMonth, byte StartDay, byte StartHour, byte StartMinute,
    byte StopYear, byte StopMonth, byte StopDay, byte StopHour, byte StopMinute)
{
    /// <summary>Throws <see cref="ArgumentException"/> unless the stop date is after the start date (as zwave-js checks).</summary>
    public void Validate()
    {
        var start = (StartYear, StartMonth, StartDay, StartHour, StartMinute);
        var stop = (StopYear, StopMonth, StopDay, StopHour, StopMinute);
        if (Comparer<(byte, byte, byte, byte, byte)>.Default.Compare(stop, start) <= 0)
            throw new ArgumentException("The stop date must be after the start date.");
    }
}

/// <summary>A daily repeating schedule (version 3).</summary>
/// <param name="Weekdays">Weekdays it repeats on.</param>
/// <param name="StartHour">Start hour (0–23).</param>
/// <param name="StartMinute">Start minute (0–59).</param>
/// <param name="DurationHour">Duration hours (0–23).</param>
/// <param name="DurationMinute">Duration minutes (0–59).</param>
public sealed record ScheduleEntryLockDailyRepeatingSchedule(IReadOnlyList<ScheduleEntryLockWeekday> Weekdays, byte StartHour, byte StartMinute,
    byte DurationHour, byte DurationMinute)
{
    /// <inheritdoc/>
    public bool Equals(ScheduleEntryLockDailyRepeatingSchedule? other) =>
        other is not null && Weekdays.SequenceEqual(other.Weekdays) && StartHour == other.StartHour && StartMinute == other.StartMinute
        && DurationHour == other.DurationHour && DurationMinute == other.DurationMinute;

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Weekdays.Count, StartHour, StartMinute, DurationHour, DurationMinute);

    internal static byte EncodeWeekdays(IEnumerable<ScheduleEntryLockWeekday> weekdays) =>
        BitMask.Encode(weekdays.Select(w => (int)w), (int)ScheduleEntryLockWeekday.Saturday, 0)[0];

    internal static List<ScheduleEntryLockWeekday> ParseWeekdays(byte mask) =>
        [.. BitMask.Parse([mask], 0).Select(v => (ScheduleEntryLockWeekday)v)];
}

/// <summary>Enables or disables the schedules of one user.</summary>
/// <param name="userId">The user.</param>
/// <param name="enabled">Enable or disable.</param>
public sealed class ScheduleEntryLockEnableSet(byte userId, bool enabled) : CommandClass
{
    /// <summary>The user.</summary>
    public byte UserId => userId;

    /// <summary>Enable or disable.</summary>
    public bool Enabled => enabled;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.EnableSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(userId).Byte(enabled ? (byte)0x01 : (byte)0x00);

    internal static ScheduleEntryLockEnableSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ScheduleEntryLockEnableSet(r.ReadByte(), r.ReadByte() == 0x01);
    }
}

/// <summary>Enables or disables the schedules of all users.</summary>
/// <param name="enabled">Enable or disable.</param>
public sealed class ScheduleEntryLockEnableAllSet(bool enabled) : CommandClass
{
    /// <summary>Enable or disable.</summary>
    public bool Enabled => enabled;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.EnableAllSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(enabled ? (byte)0x01 : (byte)0x00);

    internal static ScheduleEntryLockEnableAllSet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte() == 0x01);
}

/// <summary>Asks for the number of schedule slots.</summary>
public sealed class ScheduleEntryLockSupportedGet : CcGet<ScheduleEntryLockSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.SupportedGet;
}

/// <summary>The number of schedule slots per user.</summary>
/// <param name="numWeekDaySlots">Day-of-week slots.</param>
/// <param name="numYearDaySlots">Day-of-year slots.</param>
/// <param name="numDailyRepeatingSlots">Daily repeating slots (version 3).</param>
public sealed class ScheduleEntryLockSupportedReport(byte numWeekDaySlots, byte numYearDaySlots, byte? numDailyRepeatingSlots = null) : CommandClass
{
    /// <summary>Day-of-week slots.</summary>
    public byte NumWeekDaySlots => numWeekDaySlots;

    /// <summary>Day-of-year slots.</summary>
    public byte NumYearDaySlots => numYearDaySlots;

    /// <summary>Daily repeating slots (version 3).</summary>
    public byte? NumDailyRepeatingSlots => numDailyRepeatingSlots;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(numWeekDaySlots).Byte(numYearDaySlots).Byte(numDailyRepeatingSlots ?? 0);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("numWeekDaySlots"), (int)numWeekDaySlots);
        yield return new ValueUpdate(Value("numYearDaySlots"), (int)numYearDaySlots);
        if (numDailyRepeatingSlots is { } d) yield return new ValueUpdate(Value("numDailyRepeatingSlots"), (int)d);
    }

    internal static ScheduleEntryLockSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ScheduleEntryLockSupportedReport(r.ReadByte(), r.ReadByte(), r.TryReadByte());
    }
}

/// <summary>Sets or erases a day-of-week schedule slot.</summary>
/// <param name="userId">The user.</param>
/// <param name="slotId">The slot.</param>
/// <param name="schedule">The schedule, or null to erase the slot.</param>
public sealed class ScheduleEntryLockWeekDayScheduleSet(byte userId, byte slotId, ScheduleEntryLockWeekDaySchedule? schedule) : CommandClass
{
    /// <summary>The user.</summary>
    public byte UserId => userId;

    /// <summary>The slot.</summary>
    public byte SlotId => slotId;

    /// <summary>The schedule (null: erase).</summary>
    public ScheduleEntryLockWeekDaySchedule? Schedule => schedule;

    /// <summary>Set or erase.</summary>
    public ScheduleEntryLockSetAction Action => schedule is null ? ScheduleEntryLockSetAction.Erase : ScheduleEntryLockSetAction.Set;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.WeekDayScheduleSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)Action).Byte(userId).Byte(slotId);
        if (schedule is { } s) writer.Byte((byte)s.Weekday).Byte(s.StartHour).Byte(s.StartMinute).Byte(s.StopHour).Byte(s.StopMinute);
        else writer.Bytes([0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
    }

    internal static ScheduleEntryLockWeekDayScheduleSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var action = r.ReadByte();
        if (action > 1) throw new ArgumentException("Invalid action.");
        var userId = r.ReadByte();
        var slotId = r.ReadByte();
        if (action != (byte)ScheduleEntryLockSetAction.Set) return new ScheduleEntryLockWeekDayScheduleSet(userId, slotId, null);
        return new ScheduleEntryLockWeekDayScheduleSet(userId, slotId,
            new ScheduleEntryLockWeekDaySchedule((ScheduleEntryLockWeekday)r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte()));
    }
}

/// <summary>Asks for a day-of-week schedule slot.</summary>
/// <param name="userId">The user.</param>
/// <param name="slotId">The slot.</param>
public sealed class ScheduleEntryLockWeekDayScheduleGet(byte userId, byte slotId) : CcGet<ScheduleEntryLockWeekDayScheduleReport>
{
    /// <summary>The user.</summary>
    public byte UserId => userId;

    /// <summary>The slot.</summary>
    public byte SlotId => slotId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.WeekDayScheduleGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(userId).Byte(slotId);

    internal static ScheduleEntryLockWeekDayScheduleGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ScheduleEntryLockWeekDayScheduleGet(r.ReadByte(), r.ReadByte());
    }
}

/// <summary>A day-of-week schedule slot.</summary>
/// <param name="userId">The user.</param>
/// <param name="slotId">The slot.</param>
/// <param name="schedule">The schedule, or null when the slot is empty.</param>
public sealed class ScheduleEntryLockWeekDayScheduleReport(byte userId, byte slotId, ScheduleEntryLockWeekDaySchedule? schedule) : CommandClass
{
    /// <summary>The user.</summary>
    public byte UserId => userId;

    /// <summary>The slot.</summary>
    public byte SlotId => slotId;

    /// <summary>The schedule (null: empty).</summary>
    public ScheduleEntryLockWeekDaySchedule? Schedule => schedule;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.WeekDayScheduleReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(userId).Byte(slotId);
        if (schedule is { } s) writer.Byte((byte)s.Weekday).Byte(s.StartHour).Byte(s.StartMinute).Byte(s.StopHour).Byte(s.StopMinute);
        else writer.Bytes([0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(ScheduleEntryLockCc.Schedule(ScheduleEntryLockScheduleKind.WeekDay, userId, slotId, EndpointIndex), (object?)schedule ?? false);
    }

    internal static ScheduleEntryLockWeekDayScheduleReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var userId = r.ReadByte();
        var slotId = r.ReadByte();
        if (r.Remaining < 5) return new ScheduleEntryLockWeekDayScheduleReport(userId, slotId, null);
        var weekday = ScheduleEntryLockCc.Opt(r.ReadByte());
        var startHour = ScheduleEntryLockCc.Opt(r.ReadByte());
        var startMinute = ScheduleEntryLockCc.Opt(r.ReadByte());
        var stopHour = ScheduleEntryLockCc.Opt(r.ReadByte());
        var stopMinute = ScheduleEntryLockCc.Opt(r.ReadByte());
        if (weekday > 6 || startHour > 23 || startMinute > 59 || stopHour > 23 || stopMinute > 59)
            throw new ArgumentException("Invalid schedule.");
        if (weekday is { } w && startHour is { } sh && startMinute is { } sm && stopHour is { } eh && stopMinute is { } em)
            return new ScheduleEntryLockWeekDayScheduleReport(userId, slotId, new ScheduleEntryLockWeekDaySchedule((ScheduleEntryLockWeekday)w, sh, sm, eh, em));
        return new ScheduleEntryLockWeekDayScheduleReport(userId, slotId, null);
    }
}

/// <summary>Sets or erases a day-of-year schedule slot.</summary>
/// <param name="userId">The user.</param>
/// <param name="slotId">The slot.</param>
/// <param name="schedule">The schedule, or null to erase the slot.</param>
public sealed class ScheduleEntryLockYearDayScheduleSet(byte userId, byte slotId, ScheduleEntryLockYearDaySchedule? schedule) : CommandClass
{
    /// <summary>The user.</summary>
    public byte UserId => userId;

    /// <summary>The slot.</summary>
    public byte SlotId => slotId;

    /// <summary>The schedule (null: erase).</summary>
    public ScheduleEntryLockYearDaySchedule? Schedule => schedule;

    /// <summary>Set or erase.</summary>
    public ScheduleEntryLockSetAction Action => schedule is null ? ScheduleEntryLockSetAction.Erase : ScheduleEntryLockSetAction.Set;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.YearDayScheduleSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)Action).Byte(userId).Byte(slotId);
        YearDay.Write(writer, schedule);
    }

    internal static ScheduleEntryLockYearDayScheduleSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var action = r.ReadByte();
        if (action > 1) throw new ArgumentException("Invalid action.");
        var userId = r.ReadByte();
        var slotId = r.ReadByte();
        if (action != (byte)ScheduleEntryLockSetAction.Set) return new ScheduleEntryLockYearDayScheduleSet(userId, slotId, null);
        return new ScheduleEntryLockYearDayScheduleSet(userId, slotId, new ScheduleEntryLockYearDaySchedule(
            r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte()));
    }
}

internal static class YearDay
{
    public static void Write(PayloadWriter writer, ScheduleEntryLockYearDaySchedule? s)
    {
        if (s is null)
        {
            for (var i = 0; i < 10; i++) writer.Byte(0xFF);
            return;
        }
        writer.Byte(s.StartYear).Byte(s.StartMonth).Byte(s.StartDay).Byte(s.StartHour).Byte(s.StartMinute)
            .Byte(s.StopYear).Byte(s.StopMonth).Byte(s.StopDay).Byte(s.StopHour).Byte(s.StopMinute);
    }
}

/// <summary>Asks for a day-of-year schedule slot.</summary>
/// <param name="userId">The user.</param>
/// <param name="slotId">The slot.</param>
public sealed class ScheduleEntryLockYearDayScheduleGet(byte userId, byte slotId) : CcGet<ScheduleEntryLockYearDayScheduleReport>
{
    /// <summary>The user.</summary>
    public byte UserId => userId;

    /// <summary>The slot.</summary>
    public byte SlotId => slotId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.YearDayScheduleGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(userId).Byte(slotId);

    internal static ScheduleEntryLockYearDayScheduleGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ScheduleEntryLockYearDayScheduleGet(r.ReadByte(), r.ReadByte());
    }
}

/// <summary>A day-of-year schedule slot.</summary>
/// <param name="userId">The user.</param>
/// <param name="slotId">The slot.</param>
/// <param name="schedule">The schedule, or null when the slot is empty.</param>
public sealed class ScheduleEntryLockYearDayScheduleReport(byte userId, byte slotId, ScheduleEntryLockYearDaySchedule? schedule) : CommandClass
{
    /// <summary>The user.</summary>
    public byte UserId => userId;

    /// <summary>The slot.</summary>
    public byte SlotId => slotId;

    /// <summary>The schedule (null: empty).</summary>
    public ScheduleEntryLockYearDaySchedule? Schedule => schedule;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.YearDayScheduleReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(userId).Byte(slotId);
        YearDay.Write(writer, schedule);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(ScheduleEntryLockCc.Schedule(ScheduleEntryLockScheduleKind.YearDay, userId, slotId, EndpointIndex), (object?)schedule ?? false);
    }

    internal static ScheduleEntryLockYearDayScheduleReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var userId = r.ReadByte();
        var slotId = r.ReadByte();
        if (r.Remaining < 10) return new ScheduleEntryLockYearDayScheduleReport(userId, slotId, null);
        var f = new byte?[10];
        for (var i = 0; i < 10; i++) f[i] = ScheduleEntryLockCc.Opt(r.ReadByte());
        if (f[1] is < 1 or > 12 || f[2] is < 1 or > 31 || f[3] > 23 || f[4] > 59
            || f[6] is < 1 or > 12 || f[7] is < 1 or > 31 || f[8] > 23 || f[9] > 59)
            throw new ArgumentException("Invalid schedule.");
        if (f.Any(v => v is null)) return new ScheduleEntryLockYearDayScheduleReport(userId, slotId, null);
        return new ScheduleEntryLockYearDayScheduleReport(userId, slotId, new ScheduleEntryLockYearDaySchedule(
            f[0]!.Value, f[1]!.Value, f[2]!.Value, f[3]!.Value, f[4]!.Value, f[5]!.Value, f[6]!.Value, f[7]!.Value, f[8]!.Value, f[9]!.Value));
    }
}

/// <summary>Sets the timezone of the lock (version 2).</summary>
/// <param name="standardOffset">Standard time offset from UTC in minutes.</param>
/// <param name="dstOffset">DST offset from UTC in minutes.</param>
public sealed class ScheduleEntryLockTimeOffsetSet(int standardOffset, int dstOffset) : CommandClass
{
    /// <summary>Standard time offset in minutes.</summary>
    public int StandardOffset => standardOffset;

    /// <summary>DST offset in minutes.</summary>
    public int DstOffset => dstOffset;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.TimeOffsetSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => ScheduleEntryLockCc.WriteTimezone(writer, standardOffset, dstOffset);

    internal static ScheduleEntryLockTimeOffsetSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var (s, d) = ScheduleEntryLockCc.ParseTimezone(ref r);
        return new ScheduleEntryLockTimeOffsetSet(s, d);
    }
}

/// <summary>Asks for the timezone (version 2).</summary>
public sealed class ScheduleEntryLockTimeOffsetGet : CcGet<ScheduleEntryLockTimeOffsetReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.TimeOffsetGet;
}

/// <summary>The timezone of the lock (version 2).</summary>
/// <param name="standardOffset">Standard time offset from UTC in minutes.</param>
/// <param name="dstOffset">DST offset from UTC in minutes.</param>
public sealed class ScheduleEntryLockTimeOffsetReport(int standardOffset, int dstOffset) : CommandClass
{
    /// <summary>Standard time offset in minutes.</summary>
    public int StandardOffset => standardOffset;

    /// <summary>DST offset in minutes.</summary>
    public int DstOffset => dstOffset;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.TimeOffsetReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => ScheduleEntryLockCc.WriteTimezone(writer, standardOffset, dstOffset);

    internal static ScheduleEntryLockTimeOffsetReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var (s, d) = ScheduleEntryLockCc.ParseTimezone(ref r);
        return new ScheduleEntryLockTimeOffsetReport(s, d);
    }
}

/// <summary>Sets or erases a daily repeating schedule slot (version 3).</summary>
/// <param name="userId">The user.</param>
/// <param name="slotId">The slot.</param>
/// <param name="schedule">The schedule, or null to erase the slot.</param>
public sealed class ScheduleEntryLockDailyRepeatingScheduleSet(byte userId, byte slotId, ScheduleEntryLockDailyRepeatingSchedule? schedule) : CommandClass
{
    /// <summary>The user.</summary>
    public byte UserId => userId;

    /// <summary>The slot.</summary>
    public byte SlotId => slotId;

    /// <summary>The schedule (null: erase).</summary>
    public ScheduleEntryLockDailyRepeatingSchedule? Schedule => schedule;

    /// <summary>Set or erase.</summary>
    public ScheduleEntryLockSetAction Action => schedule is null ? ScheduleEntryLockSetAction.Erase : ScheduleEntryLockSetAction.Set;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.DailyRepeatingScheduleSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)Action).Byte(userId).Byte(slotId);
        if (schedule is { } s)
            writer.Byte(ScheduleEntryLockDailyRepeatingSchedule.EncodeWeekdays(s.Weekdays))
                .Byte(s.StartHour).Byte(s.StartMinute).Byte(s.DurationHour).Byte(s.DurationMinute);
        else writer.Bytes([0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
    }

    internal static ScheduleEntryLockDailyRepeatingScheduleSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var action = r.ReadByte();
        if (action > 1) throw new ArgumentException("Invalid action.");
        var userId = r.ReadByte();
        var slotId = r.ReadByte();
        if (action != (byte)ScheduleEntryLockSetAction.Set) return new ScheduleEntryLockDailyRepeatingScheduleSet(userId, slotId, null);
        return new ScheduleEntryLockDailyRepeatingScheduleSet(userId, slotId, new ScheduleEntryLockDailyRepeatingSchedule(
            ScheduleEntryLockDailyRepeatingSchedule.ParseWeekdays(r.ReadByte()), r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte()));
    }
}

/// <summary>Asks for a daily repeating schedule slot (version 3).</summary>
/// <param name="userId">The user.</param>
/// <param name="slotId">The slot.</param>
public sealed class ScheduleEntryLockDailyRepeatingScheduleGet(byte userId, byte slotId) : CcGet<ScheduleEntryLockDailyRepeatingScheduleReport>
{
    /// <summary>The user.</summary>
    public byte UserId => userId;

    /// <summary>The slot.</summary>
    public byte SlotId => slotId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.DailyRepeatingScheduleGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(userId).Byte(slotId);

    internal static ScheduleEntryLockDailyRepeatingScheduleGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ScheduleEntryLockDailyRepeatingScheduleGet(r.ReadByte(), r.ReadByte());
    }
}

/// <summary>A daily repeating schedule slot (version 3).</summary>
/// <param name="userId">The user.</param>
/// <param name="slotId">The slot.</param>
/// <param name="schedule">The schedule, or null when the slot is empty.</param>
public sealed class ScheduleEntryLockDailyRepeatingScheduleReport(byte userId, byte slotId, ScheduleEntryLockDailyRepeatingSchedule? schedule) : CommandClass
{
    /// <summary>The user.</summary>
    public byte UserId => userId;

    /// <summary>The slot.</summary>
    public byte SlotId => slotId;

    /// <summary>The schedule (null: empty).</summary>
    public ScheduleEntryLockDailyRepeatingSchedule? Schedule => schedule;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ScheduleEntryLock;

    /// <inheritdoc/>
    public override byte Command => ScheduleEntryLockCc.DailyRepeatingScheduleReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(userId).Byte(slotId);
        if (schedule is { } s)
            writer.Byte(ScheduleEntryLockDailyRepeatingSchedule.EncodeWeekdays(s.Weekdays))
                .Byte(s.StartHour).Byte(s.StartMinute).Byte(s.DurationHour).Byte(s.DurationMinute);
        else writer.Bytes([0, 0, 0, 0, 0]);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        object value = schedule is { Weekdays.Count: > 0 } ? schedule : false;
        yield return new ValueUpdate(ScheduleEntryLockCc.Schedule(ScheduleEntryLockScheduleKind.DailyRepeating, userId, slotId, EndpointIndex), value);
    }

    internal static ScheduleEntryLockDailyRepeatingScheduleReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var userId = r.ReadByte();
        var slotId = r.ReadByte();
        if (r.Remaining < 5 || frame.Payload.Span[2] == 0) return new ScheduleEntryLockDailyRepeatingScheduleReport(userId, slotId, null);
        var weekdays = ScheduleEntryLockDailyRepeatingSchedule.ParseWeekdays(r.ReadByte());
        var startHour = r.ReadByte();
        var startMinute = r.ReadByte();
        var durationHour = r.ReadByte();
        var durationMinute = r.ReadByte();
        if (startHour > 23 || startMinute > 59 || durationHour > 23 || durationMinute > 59) throw new ArgumentException("Invalid schedule.");
        return new ScheduleEntryLockDailyRepeatingScheduleReport(userId, slotId,
            new ScheduleEntryLockDailyRepeatingSchedule(weekdays, startHour, startMinute, durationHour, durationMinute));
    }
}
