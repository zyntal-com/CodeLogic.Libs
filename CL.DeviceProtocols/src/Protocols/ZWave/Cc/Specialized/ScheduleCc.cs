using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// From the Z-Wave specification (Release 2024A, sections 2.2.86 to 2.2.89); zwave-js does not have this command class.

/// <summary>State of a schedule.</summary>
public enum ScheduleState : byte
{
    /// <summary>The schedule ID is free.</summary>
    NotUsed = 0x00,
    /// <summary>Waiting for its start time.</summary>
    NotActive = 0x02,
    /// <summary>Running.</summary>
    Active = 0x03,
    /// <summary>Switched off.</summary>
    Disabled = 0x04,
    /// <summary>It would run now, but the override schedule holds it back.</summary>
    Overridden = 0x05,
}

/// <summary>Ways to start a schedule.</summary>
[Flags]
public enum ScheduleStartOptions : byte
{
    /// <summary>None.</summary>
    None = 0,
    /// <summary>At once.</summary>
    Now = 0x01,
    /// <summary>At an hour and minute.</summary>
    HourAndMinute = 0x02,
    /// <summary>At a date.</summary>
    Calendar = 0x04,
    /// <summary>On weekdays.</summary>
    Weekdays = 0x08,
    /// <summary>After a time (version 3).</summary>
    TimeFromNow = 0x10,
    /// <summary>Again and again after an interval (version 3).</summary>
    Recurring = 0x20,
}

/// <summary>How long an override schedule can run, other than a fixed time.</summary>
[Flags]
public enum ScheduleOverrideTypes : byte
{
    /// <summary>None.</summary>
    None = 0,
    /// <summary>Until the next regular schedule starts.</summary>
    Advance = 0x01,
    /// <summary>Until it is removed.</summary>
    RunForever = 0x02,
}

/// <summary>Weekdays of a schedule.</summary>
[Flags]
public enum ScheduleWeekdays : byte
{
    /// <summary>None given.</summary>
    None = 0,
    /// <summary>Monday.</summary>
    Monday = 0x01,
    /// <summary>Tuesday.</summary>
    Tuesday = 0x02,
    /// <summary>Wednesday.</summary>
    Wednesday = 0x04,
    /// <summary>Thursday.</summary>
    Thursday = 0x08,
    /// <summary>Friday.</summary>
    Friday = 0x10,
    /// <summary>Saturday.</summary>
    Saturday = 0x20,
    /// <summary>Sunday.</summary>
    Sunday = 0x40,
}

/// <summary>Which commands of a command class can be scheduled.</summary>
public enum ScheduleCommandSupport : byte
{
    /// <summary>All.</summary>
    All = 0x00,
    /// <summary>Those that set something.</summary>
    SetOnly = 0x01,
    /// <summary>Those that ask something.</summary>
    GetOnly = 0x02,
    /// <summary>The ones in <see cref="ScheduleSupportedCommandsReport"/> (version 4).</summary>
    Custom = 0x03,
}

/// <summary>Unit of a schedule's duration.</summary>
public enum ScheduleDurationUnit : byte
{
    /// <summary>Minutes.</summary>
    Minutes = 0x00,
    /// <summary>Hours.</summary>
    Hours = 0x01,
    /// <summary>Days.</summary>
    Days = 0x02,
    /// <summary>No time but a rule, for the override schedule only.</summary>
    Override = 0x03,
}

/// <summary>Unit of a schedule's interval.</summary>
public enum ScheduleRecurrenceUnit : byte
{
    /// <summary>Hours.</summary>
    Hours = 0x00,
    /// <summary>Days.</summary>
    Days = 0x01,
    /// <summary>Weeks.</summary>
    Weeks = 0x02,
}

/// <summary>When a schedule starts. Everything left out counts as "any": only an hour and minute means every day.</summary>
public sealed record ScheduleStart
{
    /// <summary>At once.</summary>
    public static ScheduleStart Now { get; } = new();

    /// <summary>The last two digits of the year (0–99).</summary>
    public int? Year { get; init; }

    /// <summary>The month (1–12).</summary>
    public int? Month { get; init; }

    /// <summary>The day of the month (1–31).</summary>
    public int? Day { get; init; }

    /// <summary>The weekdays; not together with a date.</summary>
    public ScheduleWeekdays Weekdays { get; init; }

    /// <summary>The hour (0–23).</summary>
    public int? Hour { get; init; }

    /// <summary>The minute (0–59).</summary>
    public int? Minute { get; init; }

    /// <summary>
    /// Whether <see cref="Day"/>, <see cref="Hour"/> and <see cref="Minute"/> are the time until the start instead of
    /// a point in time (version 3).
    /// </summary>
    public bool IsRelative { get; init; }

    /// <summary>Starts after a time (version 3).</summary>
    /// <param name="delay">The time, up to 31 days; seconds are left out.</param>
    public static ScheduleStart After(TimeSpan delay) => delay >= TimeSpan.Zero && delay < TimeSpan.FromDays(32)
        ? new() { Day = delay.Days == 0 ? null : delay.Days, Hour = delay.Hours, Minute = delay.Minutes, IsRelative = true }
        : throw new ArgumentOutOfRangeException(nameof(delay), delay, "The delay must be shorter than 32 days.");

    internal void Validate()
    {
        Check(Year, 0, 99, "year");
        Check(Month, 1, 12, "month");
        Check(Day, 1, 31, "day");
        Check(Hour, 0, 23, "hour");
        Check(Minute, 0, 59, "minute");
        if (Weekdays != ScheduleWeekdays.None && (Year ?? Month ?? Day) is not null)
            throw new ArgumentException("A schedule starts on weekdays or at a date, not both.");
        if (IsRelative && (Year ?? Month) is not null) throw new ArgumentException("A time from now has no year or month.");

        static void Check(int? value, int min, int max, string what)
        {
            if (value is { } v && (v < min || v > max)) throw new ArgumentException($"The {what} of a schedule must be between {min} and {max}, got {v}.");
        }
    }
}

/// <summary>How long a schedule runs.</summary>
/// <param name="Unit">The unit.</param>
/// <param name="Value">The length in that unit; for <see cref="ScheduleDurationUnit.Override"/> the rule.</param>
public readonly record struct ScheduleDuration(ScheduleDurationUnit Unit, ushort Value)
{
    /// <summary>
    /// Until the next regular schedule starts (override schedule only). The specification leaves this number out; 1 follows
    /// from the ones next to it.
    /// </summary>
    public static ScheduleDuration UntilNextSchedule => new(ScheduleDurationUnit.Override, 0x01);

    /// <summary>Until the schedule is removed (override schedule only).</summary>
    public static ScheduleDuration Forever => new(ScheduleDurationUnit.Override, 0x02);

    /// <summary>A number of minutes.</summary>
    public static ScheduleDuration Minutes(ushort value) => new(ScheduleDurationUnit.Minutes, value);

    /// <summary>A number of hours.</summary>
    public static ScheduleDuration Hours(ushort value) => new(ScheduleDurationUnit.Hours, value);

    /// <summary>A number of days.</summary>
    public static ScheduleDuration Days(ushort value) => new(ScheduleDurationUnit.Days, value);
}

/// <summary>After how long a schedule starts again (version 3).</summary>
/// <param name="Unit">The unit.</param>
/// <param name="Interval">1 to 15 of that unit; 0 for never.</param>
public readonly record struct ScheduleRecurrence(ScheduleRecurrenceUnit Unit, byte Interval);

/// <summary>A command class that can be scheduled.</summary>
/// <param name="CommandClass">The command class.</param>
/// <param name="Support">Which of its commands.</param>
public readonly record struct ScheduleSupportedCc(CommandClasses CommandClass, ScheduleCommandSupport Support);

/// <summary>
/// Schedule CC (0x53): a device runs commands by itself at a time and for a duration, and goes back afterwards.
/// </summary>
/// <remarks>
/// The interview reads what the device supports and the state of its schedules. Create, read and remove them with
/// <see cref="ScheduleSet"/>, <see cref="ScheduleGet"/> and <see cref="ScheduleRemove"/>. The device needs the right time
/// (Clock or Time CC). Schedule IDs are counted per block; devices of version 1 have only block 1.
/// </remarks>
public static class ScheduleCc
{
    /// <summary>Supported Get.</summary>
    public const byte SupportedGet = 0x01;
    /// <summary>Supported Report.</summary>
    public const byte SupportedReport = 0x02;
    /// <summary>Set.</summary>
    public const byte Set = 0x03;
    /// <summary>Get.</summary>
    public const byte Get = 0x04;
    /// <summary>Report.</summary>
    public const byte Report = 0x05;
    /// <summary>Remove.</summary>
    public const byte Remove = 0x06;
    /// <summary>State Set.</summary>
    public const byte StateSet = 0x07;
    /// <summary>State Get.</summary>
    public const byte StateGet = 0x08;
    /// <summary>State Report.</summary>
    public const byte StateReport = 0x09;
    /// <summary>Supported Commands Get (version 4).</summary>
    public const byte SupportedCommandsGet = 0x0A;
    /// <summary>Supported Commands Report (version 4).</summary>
    public const byte SupportedCommandsReport = 0x0B;

    /// <summary>The fallback schedule, which runs when no other does.</summary>
    public const byte FallbackScheduleId = 0xFE;
    /// <summary>The override schedule, which holds all others back.</summary>
    public const byte OverrideScheduleId = 0xFF;

    /// <summary>Names of the states.</summary>
    public static IReadOnlyDictionary<int, string> StateNames { get; } = new Dictionary<int, string>
    {
        [(int)ScheduleState.NotUsed] = "Not used",
        [(int)ScheduleState.NotActive] = "Not active",
        [(int)ScheduleState.Active] = "Active",
        [(int)ScheduleState.Disabled] = "Disabled",
        [(int)ScheduleState.Overridden] = "Held back by the override schedule",
    };

    /// <summary>"scheduleCount" of a block: the schedule IDs go from 1 to this number.</summary>
    public static ValueId ScheduleCount(byte block = 1, byte endpoint = 0) => Id("scheduleCount", block, endpoint);
    /// <summary>"startOptions" of a block: the bits of <see cref="ScheduleStartOptions"/>.</summary>
    public static ValueId StartOptions(byte block = 1, byte endpoint = 0) => Id("startOptions", block, endpoint);
    /// <summary>"supportsFallback" of a block.</summary>
    public static ValueId SupportsFallback(byte block = 1, byte endpoint = 0) => Id("supportsFallback", block, endpoint);
    /// <summary>"supportsEnabling" of a block: whether schedules can be switched on and off.</summary>
    public static ValueId SupportsEnabling(byte block = 1, byte endpoint = 0) => Id("supportsEnabling", block, endpoint);
    /// <summary>"supportsOverride" of a block.</summary>
    public static ValueId SupportsOverride(byte block = 1, byte endpoint = 0) => Id("supportsOverride", block, endpoint);
    /// <summary>"overrideTypes" of a block: the bits of <see cref="ScheduleOverrideTypes"/>.</summary>
    public static ValueId OverrideTypes(byte block = 1, byte endpoint = 0) => Id("overrideTypes", block, endpoint);
    /// <summary>"schedulableCommandClasses" of a block; not there when every command class of the device can be scheduled.</summary>
    public static ValueId SchedulableCommandClasses(byte block = 1, byte endpoint = 0) => Id("schedulableCommandClasses", block, endpoint);
    /// <summary>"blockCount".</summary>
    public static ValueId BlockCount(byte endpoint = 0) => new(CommandClasses.Schedule, endpoint, "blockCount");
    /// <summary>"overrideActive" of a block: whether the override schedule runs.</summary>
    public static ValueId OverrideActive(byte block = 1, byte endpoint = 0) => Id("overrideActive", block, endpoint);
    /// <summary>"state" of a schedule (see <see cref="ScheduleState"/>).</summary>
    public static ValueId State(byte scheduleId, byte block = 1, byte endpoint = 0) => Id("state", (block << 8) | scheduleId, endpoint);
    /// <summary>"enabled" of a schedule; it can be set when the device supports it.</summary>
    public static ValueId Enabled(byte scheduleId, byte block = 1, byte endpoint = 0) => Id("enabled", (block << 8) | scheduleId, endpoint);

    private static ValueId Id(string property, int key, byte endpoint) => new(CommandClasses.Schedule, endpoint, property, Cch.Key(key));

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Schedule, 4, new Dictionary<byte, CcParser>
    {
        [SupportedGet] = (f, _) => new ScheduleSupportedGet(Block(f.Reader().TryReadByte())),
        [SupportedReport] = ScheduleSupportedReport.Parse,
        [Set] = ScheduleSet.Parse,
        [Get] = ScheduleGet.Parse,
        [Report] = ScheduleReport.Parse,
        [Remove] = ScheduleRemove.Parse,
        [StateSet] = ScheduleStateSet.Parse,
        [StateGet] = (f, _) => new ScheduleStateGet(Block(f.Reader().TryReadByte())),
        [StateReport] = ScheduleStateReport.Parse,
        [SupportedCommandsGet] = (f, _) => new ScheduleSupportedCommandsGet(Block(f.Reader().TryReadByte())),
        [SupportedCommandsReport] = ScheduleSupportedCommandsReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, _) => id.Property == "enabled" && id.KeyAsInt() is { } key
            ? new ScheduleStateSet((byte)key, Cch.ToBool(value), (byte)(key >> 8))
            : null,
        PollValue = id => id.Property switch
        {
            "enabled" or "state" when id.KeyAsInt() is { } key => new ScheduleStateGet((byte)(key >> 8)),
            "overrideActive" when id.KeyAsInt() is { } block => new ScheduleStateGet((byte)block),
            _ => null,
        },
    };

    // Version 1 has no block, or 0 in its place.
    internal static byte Block(byte? value) => value is null or 0 ? (byte)1 : value.Value;

    internal static byte VersionOf(CcFrame frame, CcContext context) => context.GetSupportedVersion(frame.NodeId, frame.EndpointIndex, CommandClasses.Schedule);

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var blocks = 1;
            for (var block = 1; block <= blocks; block++)
            {
                ctx.Log($"querying supported schedules of block {block}...");
                var supported = await ctx.GetAsync(new ScheduleSupportedGet((byte)block), ct).ConfigureAwait(false);
                if (supported.IsFailure) return supported.Ok();
                if (ctx.Version >= 2) blocks = Math.Max(blocks, (int)supported.Value!.BlockCount);
            }
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var blocks = ctx.Version >= 2 ? Sg2.Number(ctx.GetValue(BlockCount(ctx.EndpointIndex))) ?? 1 : 1;
            for (var block = 1; block <= blocks; block++)
            {
                ctx.Log($"querying schedule states of block {block}...");
                await ctx.GetAsync(new ScheduleStateGet((byte)block), ct).ConfigureAwait(false);
            }
            return Result.Success();
        }
    }
}

/// <summary>Asks what a block of schedules supports.</summary>
/// <param name="block">The block (version 2).</param>
public sealed class ScheduleSupportedGet(byte block = 1) : CcGet<ScheduleSupportedReport>
{
    /// <summary>The block.</summary>
    public byte Block => block;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Schedule;

    /// <inheritdoc/>
    public override byte Command => ScheduleCc.SupportedGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        if (context.VersionFor(this) >= 2) writer.Byte(block);
    }

    /// <inheritdoc/>
    protected override bool Matches(ScheduleSupportedReport report) => report.Block == block;
}

/// <summary>What a block of schedules supports.</summary>
/// <param name="scheduleCount">Number of regular schedules.</param>
/// <param name="startOptions">Ways to start a schedule.</param>
/// <param name="commandClasses">What can be scheduled; null when everything can.</param>
public sealed class ScheduleSupportedReport(byte scheduleCount, ScheduleStartOptions startOptions, IReadOnlyList<ScheduleSupportedCc>? commandClasses) : CommandClass
{
    /// <summary>Number of regular schedules.</summary>
    public byte ScheduleCount => scheduleCount;

    /// <summary>Ways to start a schedule.</summary>
    public ScheduleStartOptions StartOptions => startOptions;

    /// <summary>What can be scheduled; null when every command class of the device can.</summary>
    public IReadOnlyList<ScheduleSupportedCc>? SchedulableCommandClasses => commandClasses;

    /// <summary>Whether there is a fallback schedule.</summary>
    public bool SupportsFallback { get; init; }

    /// <summary>Whether schedules can be switched on and off.</summary>
    public bool SupportsEnabling { get; init; }

    /// <summary>Whether there is an override schedule.</summary>
    public bool SupportsOverride { get; init; }

    /// <summary>How long an override schedule can run, other than a fixed time.</summary>
    public ScheduleOverrideTypes OverrideTypes { get; init; }

    /// <summary>The block.</summary>
    public byte Block { get; init; } = 1;

    /// <summary>Number of blocks.</summary>
    public byte BlockCount { get; init; } = 1;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Schedule;

    /// <inheritdoc/>
    public override byte Command => ScheduleCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        // The highest bit is set when switching on and off is NOT supported.
        writer.Byte(scheduleCount).Byte((byte)(((byte)startOptions & 0x3F) | (SupportsFallback ? 0x40 : 0) | (SupportsEnabling ? 0 : 0x80)));
        writer.Byte(commandClasses is null ? (byte)0xFF : (byte)commandClasses.Count);
        foreach (var cc in commandClasses ?? []) writer.Byte((byte)cc.CommandClass).Byte((byte)cc.Support);
        writer.Byte((byte)(((byte)OverrideTypes & 0x7F) | (SupportsOverride ? 0x80 : 0)));
        if (context.VersionFor(this) >= 2) writer.Byte(Block).Byte(BlockCount);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(ScheduleCc.ScheduleCount(Block, EndpointIndex), (int)scheduleCount);
        yield return new ValueUpdate(ScheduleCc.StartOptions(Block, EndpointIndex), (int)startOptions);
        yield return new ValueUpdate(ScheduleCc.SupportsFallback(Block, EndpointIndex), SupportsFallback);
        yield return new ValueUpdate(ScheduleCc.SupportsEnabling(Block, EndpointIndex), SupportsEnabling);
        yield return new ValueUpdate(ScheduleCc.SupportsOverride(Block, EndpointIndex), SupportsOverride);
        yield return new ValueUpdate(ScheduleCc.OverrideTypes(Block, EndpointIndex), (int)OverrideTypes);
        yield return new ValueUpdate(ScheduleCc.BlockCount(EndpointIndex), (int)BlockCount);
        if (commandClasses is not null)
            yield return new ValueUpdate(ScheduleCc.SchedulableCommandClasses(Block, EndpointIndex), Sg2.List(commandClasses.Select(c => (int)c.CommandClass)));
    }

    internal static ScheduleSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var count = r.ReadByte();
        var flags = r.ReadByte();
        var ccCount = r.ReadByte();
        List<ScheduleSupportedCc>? ccs = null;
        if (ccCount != 0xFF)
        {
            ccs = [];
            for (var i = 0; i < ccCount; i++) ccs.Add(new((CommandClasses)r.ReadByte(), (ScheduleCommandSupport)(r.ReadByte() & 0x03)));
        }
        var overrides = r.ReadByte();
        return new ScheduleSupportedReport(count, (ScheduleStartOptions)(flags & 0x3F), ccs)
        {
            SupportsFallback = (flags & 0x40) != 0,
            SupportsEnabling = (flags & 0x80) == 0,
            SupportsOverride = (overrides & 0x80) != 0,
            OverrideTypes = (ScheduleOverrideTypes)(overrides & 0x7F),
            Block = ScheduleCc.Block(r.TryReadByte()),
            BlockCount = ScheduleCc.Block(r.TryReadByte()),
        };
    }
}

/// <summary>Creates or changes a schedule. A new one is switched on.</summary>
public sealed class ScheduleSet : CommandClass
{
    /// <summary>Creates the command.</summary>
    /// <param name="scheduleId">The schedule: 1 to the number of schedules, <see cref="ScheduleCc.FallbackScheduleId"/> or <see cref="ScheduleCc.OverrideScheduleId"/>.</param>
    /// <param name="start">When it starts (not used by the fallback schedule).</param>
    /// <param name="duration">How long it runs (not used by the fallback schedule).</param>
    /// <param name="commands">The commands to run, without an address.</param>
    /// <param name="block">The block (version 2).</param>
    /// <param name="recurrence">After how long it starts again (version 3).</param>
    /// <param name="reportsToFollow">How many more commands follow with the rest of <paramref name="commands"/>, when they do not fit in one.</param>
    /// <exception cref="ArgumentException">A field is out of range or not allowed for this schedule.</exception>
    public ScheduleSet(byte scheduleId, ScheduleStart start, ScheduleDuration duration, IReadOnlyList<CommandClass> commands, byte block = 1,
        ScheduleRecurrence recurrence = default, byte reportsToFollow = 0)
    {
        if (scheduleId == 0) throw new ArgumentException("Schedule IDs start at 1.");
        if (duration.Unit == ScheduleDurationUnit.Override && scheduleId != ScheduleCc.OverrideScheduleId)
            throw new ArgumentException("Only the override schedule can run without a fixed duration.");
        if (recurrence.Interval > 15) throw new ArgumentException($"The interval of a schedule must be between 0 and 15, got {recurrence.Interval}.");
        start.Validate();
        ScheduleId = scheduleId;
        Start = start;
        Duration = duration;
        Commands = commands;
        Block = block;
        Recurrence = recurrence;
        ReportsToFollow = reportsToFollow;
    }

    /// <summary>The schedule.</summary>
    public byte ScheduleId { get; }

    /// <summary>When it starts.</summary>
    public ScheduleStart Start { get; }

    /// <summary>How long it runs.</summary>
    public ScheduleDuration Duration { get; }

    /// <summary>The commands to run.</summary>
    public IReadOnlyList<CommandClass> Commands { get; }

    /// <summary>The block.</summary>
    public byte Block { get; }

    /// <summary>After how long it starts again.</summary>
    public ScheduleRecurrence Recurrence { get; }

    /// <summary>How many more commands follow.</summary>
    public byte ReportsToFollow { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Schedule;

    /// <inheritdoc/>
    public override byte Command => ScheduleCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(ScheduleId).Byte(context.VersionFor(this) >= 2 ? Block : (byte)0);
        if (ScheduleId == ScheduleCc.FallbackScheduleId) writer.Bytes(new byte[8]);
        else ScheduleFields.Write(writer, Start, Duration, Recurrence.Interval, (byte)((byte)Recurrence.Unit << 5));
        ScheduleFields.WriteCommands(writer, this, ReportsToFollow, Commands, context);
    }

    internal static ScheduleSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var id = r.ReadByte();
        var block = ScheduleCc.Block(r.ReadByte());
        var (start, duration, high, dayFlags) = ScheduleFields.Read(ref r);
        var (follow, commands) = ScheduleFields.ReadCommands(ref r, frame, context);
        return new ScheduleSet(id, start, duration, commands, block, new((ScheduleRecurrenceUnit)((dayFlags >> 5) & 0x03), high), follow);
    }
}

/// <summary>Asks for a schedule.</summary>
/// <param name="scheduleId">The schedule.</param>
/// <param name="block">The block (version 2).</param>
/// <param name="recurrence">Whether to report the interval instead of the state (version 3).</param>
public sealed class ScheduleGet(byte scheduleId, byte block = 1, bool recurrence = false) : CcGet<ScheduleReport>
{
    /// <summary>The schedule.</summary>
    public byte ScheduleId => scheduleId;

    /// <summary>The block.</summary>
    public byte Block => block;

    /// <summary>Whether to report the interval instead of the state.</summary>
    public bool Recurrence => recurrence;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Schedule;

    /// <inheritdoc/>
    public override byte Command => ScheduleCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var version = context.VersionFor(this);
        writer.Byte(scheduleId);
        if (version >= 2) writer.Byte(block);
        if (version >= 3) writer.Byte(recurrence ? (byte)0x80 : (byte)0);
    }

    /// <inheritdoc/>
    protected override bool Matches(ScheduleReport report) => report.ScheduleId == scheduleId && report.Block == block;

    internal static ScheduleGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ScheduleGet(r.ReadByte(), ScheduleCc.Block(r.TryReadByte()), (r.TryReadByte() & 0x80) is 0x80);
    }
}

/// <summary>A schedule.</summary>
/// <param name="scheduleId">The schedule.</param>
/// <param name="start">When it starts.</param>
/// <param name="duration">How long it runs; the time left when it was started at once.</param>
/// <param name="commands">The commands it runs; none when the schedule is not used.</param>
/// <param name="block">The block.</param>
/// <param name="reportsToFollow">How many more reports follow.</param>
public sealed class ScheduleReport(byte scheduleId, ScheduleStart start, ScheduleDuration duration, IReadOnlyList<CommandClass> commands, byte block = 1,
    byte reportsToFollow = 0) : CommandClass, IPartialReport
{
    int IPartialReport.PartialSession => (block << 8) | scheduleId;

    CommandClass IPartialReport.Merge(IReadOnlyList<CommandClass> segments) => segments[^1].AddressedLike(
        new ScheduleReport(scheduleId, start, duration, [.. segments.Cast<ScheduleReport>().SelectMany(s => s.Commands)], block)
        {
            State = State,
            Recurrence = Recurrence,
        });

    /// <summary>The schedule.</summary>
    public byte ScheduleId => scheduleId;

    /// <summary>When it starts.</summary>
    public ScheduleStart Start => start;

    /// <summary>How long it runs; the time left when it was started at once.</summary>
    public ScheduleDuration Duration => duration;

    /// <summary>The commands it runs.</summary>
    public IReadOnlyList<CommandClass> Commands => commands;

    /// <summary>The block.</summary>
    public byte Block => block;

    /// <inheritdoc/>
    public byte ReportsToFollow => reportsToFollow;

    /// <summary>Its state; null when the interval was asked for.</summary>
    public ScheduleState? State { get; init; }

    /// <summary>After how long it starts again; null unless it was asked for (version 3).</summary>
    public ScheduleRecurrence? Recurrence { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Schedule;

    /// <inheritdoc/>
    public override byte Command => ScheduleCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(scheduleId).Byte(context.VersionFor(this) >= 2 ? block : (byte)0);
        if (Recurrence is { } recurrence) ScheduleFields.Write(writer, start, duration, recurrence.Interval, (byte)(0x80 | ((byte)recurrence.Unit << 5)));
        else ScheduleFields.Write(writer, start, duration, (byte)(State ?? ScheduleState.NotUsed), 0);
        ScheduleFields.WriteCommands(writer, this, reportsToFollow, commands, context);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() => GetValues(_ => null);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        if (State is not { } state) return [];
        if (scheduleId == ScheduleCc.OverrideScheduleId)
            return [new ValueUpdate(ScheduleCc.OverrideActive(block, EndpointIndex), state == ScheduleState.Active, ScheduleFields.OverrideMetadata)];
        return ScheduleFields.StateValues(scheduleId, block, EndpointIndex, state, storedValue);
    }

    internal static ScheduleReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var id = r.ReadByte();
        var block = ScheduleCc.Block(r.ReadByte());
        var (start, duration, high, dayFlags) = ScheduleFields.Read(ref r);
        var (follow, commands) = ScheduleFields.ReadCommands(ref r, frame, context);
        var hasRecurrence = (dayFlags & 0x80) != 0;
        return new ScheduleReport(id, start, duration, commands, block, follow)
        {
            State = hasRecurrence ? null : ScheduleFields.ToState(high),
            Recurrence = hasRecurrence ? new((ScheduleRecurrenceUnit)((dayFlags >> 5) & 0x03), high) : null,
        };
    }
}

/// <summary>Removes schedules.</summary>
/// <param name="scheduleId">The schedule; 0 for all of the block.</param>
/// <param name="block">The block (version 2); 0 together with schedule 0 for all blocks.</param>
public sealed class ScheduleRemove(byte scheduleId, byte block = 1) : CommandClass
{
    /// <summary>The schedule.</summary>
    public byte ScheduleId => scheduleId;

    /// <summary>The block.</summary>
    public byte Block => block;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Schedule;

    /// <inheritdoc/>
    public override byte Command => ScheduleCc.Remove;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(scheduleId);
        if (context.VersionFor(this) >= 2) writer.Byte(block);
    }

    internal static ScheduleRemove Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ScheduleRemove(r.ReadByte(), r.TryReadByte() ?? 1);
    }
}

/// <summary>Switches schedules on or off without removing them.</summary>
/// <param name="scheduleId">The schedule; 0 for all of the block. Not the override schedule.</param>
/// <param name="enabled">On or off.</param>
/// <param name="block">The block (version 2); 0 together with schedule 0 for all blocks.</param>
public sealed class ScheduleStateSet(byte scheduleId, bool enabled, byte block = 1) : CommandClass
{
    /// <summary>The schedule.</summary>
    public byte ScheduleId => scheduleId;

    /// <summary>On or off.</summary>
    public bool Enabled => enabled;

    /// <summary>The block.</summary>
    public byte Block => block;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Schedule;

    /// <inheritdoc/>
    public override byte Command => ScheduleCc.StateSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(scheduleId).Byte(enabled ? (byte)0xFF : (byte)0);
        if (context.VersionFor(this) >= 2) writer.Byte(block);
    }

    internal static ScheduleStateSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new ScheduleStateSet(r.ReadByte(), r.ReadByte() != 0, r.TryReadByte() ?? 1);
    }
}

/// <summary>Asks for the states of all schedules of a block.</summary>
/// <param name="block">The block (version 2).</param>
public sealed class ScheduleStateGet(byte block = 1) : CcGet<ScheduleStateReport>
{
    /// <summary>The block.</summary>
    public byte Block => block;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Schedule;

    /// <inheritdoc/>
    public override byte Command => ScheduleCc.StateGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        if (context.VersionFor(this) >= 2) writer.Byte(block);
    }

    /// <inheritdoc/>
    protected override bool Matches(ScheduleStateReport report) => report.Block == block;
}

/// <summary>The states of all schedules of a block.</summary>
/// <param name="scheduleCount">Number of regular schedules.</param>
/// <param name="overrideActive">Whether the override schedule runs.</param>
/// <param name="states">The states of schedule 1 and up; null for one that is not defined.</param>
/// <param name="block">The block.</param>
/// <param name="reportsToFollow">How many more reports follow.</param>
public sealed class ScheduleStateReport(byte scheduleCount, bool overrideActive, IReadOnlyList<ScheduleState?> states, byte block = 1,
    byte reportsToFollow = 0) : CommandClass, IPartialReport
{
    int IPartialReport.PartialSession => block;

    CommandClass IPartialReport.Merge(IReadOnlyList<CommandClass> segments) => segments[^1].AddressedLike(
        new ScheduleStateReport(scheduleCount, overrideActive, [.. segments.Cast<ScheduleStateReport>().SelectMany(s => s.States).Take(scheduleCount)], block));

    /// <summary>Number of regular schedules.</summary>
    public byte ScheduleCount => scheduleCount;

    /// <summary>Whether the override schedule runs.</summary>
    public bool OverrideActive => overrideActive;

    /// <summary>The states of schedule 1 and up; null for one that is not defined.</summary>
    public IReadOnlyList<ScheduleState?> States => states;

    /// <summary>The block.</summary>
    public byte Block => block;

    /// <inheritdoc/>
    public byte ReportsToFollow => reportsToFollow;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Schedule;

    /// <inheritdoc/>
    public override byte Command => ScheduleCc.StateReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(scheduleCount).Byte((byte)((reportsToFollow << 1) | (overrideActive ? 1 : 0)));
        for (var i = 0; i < states.Count; i += 2)
            writer.Byte((byte)((byte)(states[i] ?? 0) | (i + 1 < states.Count ? (byte)(states[i + 1] ?? 0) << 4 : 0)));
        if (context.VersionFor(this) >= 2) writer.Byte(block);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() => GetValues(_ => null);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        yield return new ValueUpdate(ScheduleCc.OverrideActive(block, EndpointIndex), overrideActive, ScheduleFields.OverrideMetadata);
        for (var i = 0; i < states.Count; i++)
        {
            if (states[i] is not { } state) continue;
            foreach (var update in ScheduleFields.StateValues((byte)(i + 1), block, EndpointIndex, state, storedValue)) yield return update;
        }
    }

    internal static ScheduleStateReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var count = r.ReadByte();
        var flags = r.ReadByte();
        var data = r.ReadRest();
        byte block = 1;
        if (ScheduleCc.VersionOf(frame, context) >= 2)
        {
            if (data.Length == 0) throw new PayloadTooShortException(3, 2);
            block = ScheduleCc.Block(data[^1]);
            data = data[..^1];
        }
        var states = new List<ScheduleState?>();
        foreach (var b in data)
        {
            states.Add(ScheduleFields.ToState(b & 0x0F));
            states.Add(ScheduleFields.ToState(b >> 4));
        }
        return new ScheduleStateReport(count, (flags & 0x01) != 0, [.. states.Take(count)], block, (byte)(flags >> 1));
    }
}

/// <summary>Asks for the commands that can be scheduled (version 4).</summary>
/// <param name="block">The block.</param>
public sealed class ScheduleSupportedCommandsGet(byte block = 1) : CcGet<ScheduleSupportedCommandsReport>
{
    /// <summary>The block.</summary>
    public byte Block => block;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Schedule;

    /// <inheritdoc/>
    public override byte Command => ScheduleCc.SupportedCommandsGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(block);

    /// <inheritdoc/>
    protected override bool Matches(ScheduleSupportedCommandsReport report) => report.Block == block;
}

/// <summary>The commands that can be scheduled (version 4).</summary>
/// <param name="block">The block.</param>
/// <param name="commands">The command bytes per command class.</param>
public sealed class ScheduleSupportedCommandsReport(byte block, IReadOnlyDictionary<CommandClasses, IReadOnlyList<byte>> commands) : CommandClass
{
    /// <summary>The block.</summary>
    public byte Block => block;

    /// <summary>The command bytes per command class.</summary>
    public IReadOnlyDictionary<CommandClasses, IReadOnlyList<byte>> Commands => commands;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Schedule;

    /// <inheritdoc/>
    public override byte Command => ScheduleCc.SupportedCommandsReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(block).Byte((byte)commands.Count);
        foreach (var (cc, list) in commands)
        {
            if ((ushort)cc >= 0xF100) writer.UInt16((ushort)cc);
            else writer.Byte((byte)cc);
            writer.Byte((byte)list.Count).Bytes([.. list]);
        }
    }

    internal static ScheduleSupportedCommandsReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var block = ScheduleCc.Block(r.ReadByte());
        var count = r.ReadByte();
        var commands = new Dictionary<CommandClasses, IReadOnlyList<byte>>();
        for (var i = 0; i < count; i++)
        {
            int cc = r.ReadByte();
            if (cc >= 0xF1) cc = (cc << 8) | r.ReadByte();
            commands[(CommandClasses)cc] = r.ReadBytes(r.ReadByte()).ToArray();
        }
        return new ScheduleSupportedCommandsReport(block, commands);
    }
}

// The fields that Schedule Set and Schedule Report have in common.
internal static class ScheduleFields
{
    public static ValueMetadata OverrideMetadata { get; } = ValueMetadata.ReadOnlyBoolean("Override schedule active");

    private static readonly IReadOnlyDictionary<long, string> StateStates = Sg2.States(ScheduleCc.StateNames);

    // 1, 6 and 7 are old forms of 0, 2 and 4; the rest is reserved.
    public static ScheduleState? ToState(int value) => value switch
    {
        0 or 1 => ScheduleState.NotUsed,
        2 or 6 => ScheduleState.NotActive,
        3 => ScheduleState.Active,
        4 or 7 => ScheduleState.Disabled,
        5 => ScheduleState.Overridden,
        _ => null,
    };

    public static IEnumerable<ValueUpdate> StateValues(byte scheduleId, byte block, byte endpoint, ScheduleState state, Func<ValueId, object?> storedValue)
    {
        var name = scheduleId == ScheduleCc.FallbackScheduleId ? "Fallback schedule" : $"Schedule {scheduleId}";
        if (block != 1) name += $" of block {block}";
        yield return new ValueUpdate(ScheduleCc.State(scheduleId, block, endpoint), (int)state,
            ValueMetadata.ReadOnlyNumber($"{name}: state", 0, 15) with { States = StateStates });
        // An unused schedule is neither on nor off.
        yield return new ValueUpdate(ScheduleCc.Enabled(scheduleId, block, endpoint), state == ScheduleState.NotUsed ? null : state != ScheduleState.Disabled,
            ValueMetadata.ReadOnlyBoolean($"{name}: enabled") with { Writeable = storedValue(ScheduleCc.SupportsEnabling(block, endpoint)) is true });
    }

    // Start year to duration: 8 bytes. "highNibble" shares a byte with the month, "dayFlags" with the day.
    public static void Write(PayloadWriter writer, ScheduleStart start, ScheduleDuration duration, byte highNibble, byte dayFlags) => writer
        .Byte((byte)(start.Year ?? 0xFF))
        .Byte((byte)((highNibble << 4) | (start.Month ?? 0)))
        .Byte((byte)(dayFlags | (start.Day ?? 0)))
        .Byte((byte)start.Weekdays)
        .Byte((byte)(((byte)duration.Unit << 5) | (start.Hour ?? 0x1F)))
        .Byte((byte)((start.IsRelative ? 0x40 : 0) | (start.Minute ?? 0x3F)))
        .UInt16(duration.Value);

    public static (ScheduleStart Start, ScheduleDuration Duration, byte HighNibble, byte DayFlags) Read(ref PayloadReader r)
    {
        var year = r.ReadByte();
        var month = r.ReadByte();
        var day = r.ReadByte();
        var weekdays = (ScheduleWeekdays)(r.ReadByte() & 0x7F);
        var hour = r.ReadByte();
        var minute = r.ReadByte();
        var start = new ScheduleStart
        {
            Year = year == 0xFF ? null : year,
            Month = (month & 0x0F) == 0 ? null : month & 0x0F,
            Day = (day & 0x1F) == 0 ? null : day & 0x1F,
            Weekdays = weekdays,
            Hour = (hour & 0x1F) == 0x1F ? null : hour & 0x1F,
            Minute = (minute & 0x3F) == 0x3F ? null : minute & 0x3F,
            IsRelative = (minute & 0x40) != 0,
        };
        return (start, new ScheduleDuration((ScheduleDurationUnit)(hour >> 5), r.ReadUInt16()), (byte)(month >> 4), (byte)(day & 0xE0));
    }

    public static void WriteCommands(PayloadWriter writer, CommandClass outer, byte reportsToFollow, IReadOnlyList<CommandClass> commands, CcContext context)
    {
        writer.Byte(reportsToFollow).Byte((byte)commands.Count);
        foreach (var command in commands)
        {
            // Some commands look different per version of the node they go to.
            command.NodeId = outer.NodeId;
            command.EndpointIndex = outer.EndpointIndex;
            var bytes = command.Serialize(context);
            writer.Byte((byte)bytes.Length).Bytes(bytes);
        }
    }

    public static (byte ReportsToFollow, IReadOnlyList<CommandClass> Commands) ReadCommands(ref PayloadReader r, CcFrame frame, CcContext context)
    {
        var follow = r.ReadByte();
        var count = r.ReadByte();
        var commands = new List<CommandClass>();
        for (var i = 0; i < count; i++)
            commands.Add(CcRegistry.Parse(r.ReadBytes(r.ReadByte()).ToArray(), frame.NodeId, context, frame.EndpointIndex));
        return (follow, commands);
    }
}
