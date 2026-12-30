using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/TimeCC.ts (implemented version 2).

/// <summary>Daylight saving information of a time zone, as Time CC V2 sends it.</summary>
/// <remarks>Ported from zwave-js <c>DSTInfo</c> / <c>getDSTInfo</c> (core/src/util/date.ts).</remarks>
/// <param name="StartDate">When DST starts (UTC).</param>
/// <param name="EndDate">When DST ends (UTC).</param>
/// <param name="StandardOffset">Standard offset from UTC in minutes.</param>
/// <param name="DstOffset">Offset from UTC during DST in minutes.</param>
public readonly record struct DstInfo(DateTime StartDate, DateTime EndDate, int StandardOffset, int DstOffset)
{
    /// <summary>
    /// A fallback without DST shift: starts March 31st and ends October 31st, both 01:00 UTC.
    /// </summary>
    /// <param name="offset">Used for both offsets (minutes).</param>
    /// <param name="year">The year.</param>
    public static DstInfo Default(int offset, int year) =>
        new(new DateTime(year, 3, 31, 1, 0, 0, DateTimeKind.Utc), new DateTime(year, 10, 31, 1, 0, 0, DateTimeKind.Utc), offset, offset);

    /// <summary>The DST information of a time zone around <paramref name="now"/> (the local zone and current time by default).</summary>
    public static DstInfo For(TimeZoneInfo? zone = null, DateTime? now = null)
    {
        var tz = zone ?? TimeZoneInfo.Local;
        var utcNow = (now ?? DateTime.UtcNow).ToUniversalTime();
        int Offset(DateTime utc) => (int)Math.Round(tz.GetUtcOffset(utc).TotalMinutes);

        var halfAYearAgo = utcNow.AddMonths(-6);
        var inAHalfYear = utcNow.AddMonths(6);
        if (Offset(utcNow) == Offset(halfAYearAgo) || Offset(utcNow) == Offset(inAHalfYear))
            return Default(Offset(utcNow), utcNow.Year); // no DST in this zone

        int[] offsets = [Offset(utcNow), Offset(inAHalfYear)];
        DateTime?[] dates = [FindSwitchDate(halfAYearAgo, utcNow, offsets[0]), FindSwitchDate(utcNow, inAHalfYear, offsets[1])];
        if (dates[0] is not { } d0 || dates[1] is not { } d1) return Default(Offset(utcNow), utcNow.Year);

        // DST is always the higher offset
        return offsets[0] > offsets[1]
            ? new DstInfo(d0, d1, offsets[1], offsets[0])
            : new DstInfo(d1, d0, offsets[0], offsets[1]);

        DateTime? FindSwitchDate(DateTime date1, DateTime date2, int offset)
        {
            var step = TimeSpan.FromMinutes(1);
            while (date1 < date2)
            {
                var midTicks = (date1.Ticks + date2.Ticks) / 2;
                var mid = new DateTime(midTicks - midTicks % step.Ticks, DateTimeKind.Utc);
                if (Offset(mid) == offset) date2 = mid;
                else date1 = mid + step;
            }
            return Offset(date1) == offset ? date1 : null;
        }
    }
}

/// <summary>Time CC (0x8A): the node asks for (V1) or is told (V2) time, date and time zone.</summary>
public static class TimeCc
{
    /// <summary>Time Get.</summary>
    public const byte TimeGet = 0x01;
    /// <summary>Time Report.</summary>
    public const byte TimeReport = 0x02;
    /// <summary>Date Get.</summary>
    public const byte DateGet = 0x03;
    /// <summary>Date Report.</summary>
    public const byte DateReport = 0x04;
    /// <summary>Time Offset Set (V2).</summary>
    public const byte TimeOffsetSet = 0x05;
    /// <summary>Time Offset Get (V2).</summary>
    public const byte TimeOffsetGet = 0x06;
    /// <summary>Time Offset Report (V2).</summary>
    public const byte TimeOffsetReport = 0x07;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Time, 2, new Dictionary<byte, CcParser>
    {
        [TimeGet] = (_, _) => new TimeTimeGet(),
        [TimeReport] = TimeTimeReport.Parse,
        [DateGet] = (_, _) => new TimeDateGet(),
        [DateReport] = TimeDateReport.Parse,
        [TimeOffsetSet] = TimeTimeOffsetSet.Parse,
        [TimeOffsetGet] = (_, _) => new TimeTimeOffsetGet(),
        [TimeOffsetReport] = TimeTimeOffsetReport.Parse,
    })
    {
        Interviewer = new TimeInterviewer(),
    };

    /// <summary>Decodes the 3-byte time zone structure into standard and DST offsets (minutes).</summary>
    /// <remarks>Ported from zwave-js <c>parseTimezone</c> (cc/src/lib/serializers.ts).</remarks>
    public static (int StandardOffset, int DstOffset) ParseTimezone(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3) throw new PayloadTooShortException(3, data.Length);
        var hourSign = (data[0] & 0x80) != 0;
        var hour = data[0] & 0x7F;
        var minute = data[1];
        var standard = (hourSign ? -1 : 1) * (hour * 60 + minute);
        var deltaSign = (data[2] & 0x80) != 0;
        var delta = data[2] & 0x7F;
        return (standard, standard + (deltaSign ? -1 : 1) * delta);
    }

    /// <summary>Encodes standard and DST offsets (minutes) as the 3-byte time zone structure.</summary>
    /// <remarks>Ported from zwave-js <c>encodeTimezone</c>. Throws <see cref="ArgumentException"/> for invalid offsets.</remarks>
    public static PayloadWriter WriteTimezone(this PayloadWriter writer, int standardOffset, int dstOffset)
    {
        if (Math.Abs(standardOffset) >= 24 * 60 || Math.Abs(dstOffset) >= 24 * 60) throw new ArgumentException("The given timezone is not valid!");
        var minutes = Math.Abs(standardOffset) % 60;
        var hour = Math.Abs(standardOffset) / 60;
        var hourSign = standardOffset < 0 ? 1 : 0;
        var delta = dstOffset - standardOffset;
        var deltaMinutes = Math.Abs(delta);
        var deltaSign = delta < 0 ? 1 : 0;
        if (deltaMinutes > 0x7F) throw new ArgumentException("The given timezone is not valid!");
        return writer.Byte((byte)((hourSign << 7) | (hour & 0x7F))).Byte((byte)minutes).Byte((byte)((deltaSign << 7) | (deltaMinutes & 0x7F)));
    }

    internal static (int Standard, int Dst, DateTime Start, DateTime End) ParseOffset(CcFrame frame)
    {
        var p = frame.Payload.Span;
        if (p.Length < 9) throw new PayloadTooShortException(9, p.Length);
        var (standard, dst) = ParseTimezone(p);
        var year = DateTime.UtcNow.Year;
        return (standard, dst, UtcDate(year, p[3], p[4], p[5]), UtcDate(year, p[6], p[7], p[8]));
    }

    // Date.UTC(year, month - 1, day, hour) with JS overflow semantics for out-of-range fields.
    private static DateTime UtcDate(int year, int month, int day, int hour) =>
        new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(month - 1).AddDays(day - 1).AddHours(hour);

    internal static void WriteOffset(PayloadWriter writer, int standard, int dst, DateTime start, DateTime end)
    {
        start = start.ToUniversalTime();
        end = end.ToUniversalTime();
        writer.WriteTimezone(standard, dst)
            .Byte((byte)start.Month).Byte((byte)start.Day).Byte((byte)start.Hour)
            .Byte((byte)end.Month).Byte((byte)end.Day).Byte((byte)end.Hour);
    }

    private sealed class TimeInterviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            // Synchronize the node's time zone
            if (ctx.Version >= 2)
            {
                ctx.Log("setting timezone information...");
                var tz = DstInfo.For();
                var r = await ctx.SendAsync(new TimeTimeOffsetSet(tz.StandardOffset, tz.DstOffset, tz.StartDate, tz.EndDate), ct).ConfigureAwait(false);
                if (r.IsFailure) return r;
            }
            return Result.Success();
        }
    }
}

/// <summary>Asks for the time.</summary>
public sealed class TimeTimeGet : CcGet<TimeTimeReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Time;

    /// <inheritdoc/>
    public override byte Command => TimeCc.TimeGet;
}

/// <summary>The time.</summary>
/// <param name="hour">Hour (0–23).</param>
/// <param name="minute">Minute (0–59).</param>
/// <param name="second">Second (0–59).</param>
public sealed class TimeTimeReport(byte hour, byte minute, byte second) : CommandClass
{
    /// <summary>Hour.</summary>
    public byte Hour => hour;

    /// <summary>Minute.</summary>
    public byte Minute => minute;

    /// <summary>Second.</summary>
    public byte Second => second;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Time;

    /// <inheritdoc/>
    public override byte Command => TimeCc.TimeReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(hour & 0x1F)).Byte(minute).Byte(second);

    internal static TimeTimeReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var hour = (byte)(r.ReadByte() & 0x1F);
        var minute = r.ReadByte();
        var second = r.ReadByte();
        if (hour > 23 || minute > 59 || second > 59) throw new ArgumentException("Invalid time.");
        return new TimeTimeReport(hour, minute, second);
    }
}

/// <summary>Asks for the date.</summary>
public sealed class TimeDateGet : CcGet<TimeDateReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Time;

    /// <inheritdoc/>
    public override byte Command => TimeCc.DateGet;
}

/// <summary>The date.</summary>
/// <param name="year">Year.</param>
/// <param name="month">Month (1–12).</param>
/// <param name="day">Day (1–31).</param>
public sealed class TimeDateReport(ushort year, byte month, byte day) : CommandClass
{
    /// <summary>Year.</summary>
    public ushort Year => year;

    /// <summary>Month.</summary>
    public byte Month => month;

    /// <summary>Day.</summary>
    public byte Day => day;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Time;

    /// <inheritdoc/>
    public override byte Command => TimeCc.DateReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt16(year).Byte(month).Byte(day);

    internal static TimeDateReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var year = r.ReadUInt16();
        var month = r.ReadByte();
        var day = r.ReadByte();
        if (month is < 1 or > 12 || day is < 1 or > 31) throw new ArgumentException("Invalid date.");
        return new TimeDateReport(year, month, day);
    }
}

/// <summary>Sets the time zone (V2).</summary>
/// <param name="standardOffset">Standard offset from UTC in minutes.</param>
/// <param name="dstOffset">Offset from UTC during DST in minutes.</param>
/// <param name="dstStart">When DST starts (month, day and hour in UTC are sent).</param>
/// <param name="dstEnd">When DST ends.</param>
public sealed class TimeTimeOffsetSet(int standardOffset, int dstOffset, DateTime dstStart, DateTime dstEnd) : CommandClass
{
    /// <summary>Standard offset (minutes).</summary>
    public int StandardOffset => standardOffset;

    /// <summary>DST offset (minutes).</summary>
    public int DstOffset => dstOffset;

    /// <summary>DST start.</summary>
    public DateTime DstStart => dstStart;

    /// <summary>DST end.</summary>
    public DateTime DstEnd => dstEnd;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Time;

    /// <inheritdoc/>
    public override byte Command => TimeCc.TimeOffsetSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => TimeCc.WriteOffset(writer, standardOffset, dstOffset, dstStart, dstEnd);

    internal static TimeTimeOffsetSet Parse(CcFrame frame, CcContext context)
    {
        var (s, d, start, end) = TimeCc.ParseOffset(frame);
        return new TimeTimeOffsetSet(s, d, start, end);
    }
}

/// <summary>Asks for the time zone (V2).</summary>
public sealed class TimeTimeOffsetGet : CcGet<TimeTimeOffsetReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Time;

    /// <inheritdoc/>
    public override byte Command => TimeCc.TimeOffsetGet;
}

/// <summary>The time zone (V2). DST dates are placed in the current year, as zwave-js does.</summary>
/// <param name="standardOffset">Standard offset from UTC in minutes.</param>
/// <param name="dstOffset">Offset from UTC during DST in minutes.</param>
/// <param name="dstStart">When DST starts (UTC).</param>
/// <param name="dstEnd">When DST ends (UTC).</param>
public sealed class TimeTimeOffsetReport(int standardOffset, int dstOffset, DateTime dstStart, DateTime dstEnd) : CommandClass
{
    /// <summary>Standard offset (minutes).</summary>
    public int StandardOffset => standardOffset;

    /// <summary>DST offset (minutes).</summary>
    public int DstOffset => dstOffset;

    /// <summary>DST start.</summary>
    public DateTime DstStart => dstStart;

    /// <summary>DST end.</summary>
    public DateTime DstEnd => dstEnd;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Time;

    /// <inheritdoc/>
    public override byte Command => TimeCc.TimeOffsetReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => TimeCc.WriteOffset(writer, standardOffset, dstOffset, dstStart, dstEnd);

    internal static TimeTimeOffsetReport Parse(CcFrame frame, CcContext context)
    {
        var (s, d, start, end) = TimeCc.ParseOffset(frame);
        return new TimeTimeOffsetReport(s, d, start, end);
    }
}
