using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/ClockCC.ts (implemented version 1).

/// <summary>Days of the week as Clock CC encodes them.</summary>
public enum ClockWeekday : byte
{
    /// <summary>Unknown.</summary>
    Unknown = 0,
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
    /// <summary>Sunday.</summary>
    Sunday = 7,
}

/// <summary>Clock CC (0x81): the node's weekday and time of day.</summary>
public static class ClockCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x04;
    /// <summary>Get.</summary>
    public const byte Get = 0x05;
    /// <summary>Report.</summary>
    public const byte Report = 0x06;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Clock, 1, new Dictionary<byte, CcParser>
    {
        [Set] = ClockSet.Parse,
        [Get] = (_, _) => new ClockGet(),
        [Report] = ClockReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("requesting current clock setting...");
            var resp = await ctx.GetAsync(new ClockGet(), ct);
            if (resp.IsSuccess)
            {
                var r = resp.Value!;
                ctx.Log($"received current clock setting: {(r.Weekday != ClockWeekday.Unknown ? r.Weekday + ", " : "")}{r.Hour:00}:{r.Minute:00}");
            }
            return CodeLogic.Core.Results.Result.Success();
        }),
    };

    internal static (ClockWeekday Weekday, byte Hour, byte Minute) ParseTime(CcFrame frame)
    {
        var r = frame.Reader();
        var b = r.ReadByte();
        var minute = r.ReadByte();
        var weekday = (ClockWeekday)(b >> 5);
        var hour = (byte)(b & 0x1F);
        if (weekday > ClockWeekday.Sunday || hour > 23 || minute > 59) throw new ArgumentException("Invalid clock setting.");
        return (weekday, hour, minute);
    }

    internal static void WriteTime(PayloadWriter writer, ClockWeekday weekday, byte hour, byte minute) =>
        writer.Byte((byte)((((byte)weekday & 0x07) << 5) | (hour & 0x1F))).Byte(minute);
}

/// <summary>Sets the clock.</summary>
/// <param name="hour">Hour (0–23).</param>
/// <param name="minute">Minute (0–59).</param>
/// <param name="weekday">Weekday (unknown when not given).</param>
public sealed class ClockSet(byte hour, byte minute, ClockWeekday weekday = ClockWeekday.Unknown) : CommandClass
{
    /// <summary>Weekday.</summary>
    public ClockWeekday Weekday => weekday;

    /// <summary>Hour.</summary>
    public byte Hour => hour;

    /// <summary>Minute.</summary>
    public byte Minute => minute;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Clock;

    /// <inheritdoc/>
    public override byte Command => ClockCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => ClockCc.WriteTime(writer, weekday, hour, minute);

    internal static ClockSet Parse(CcFrame frame, CcContext context)
    {
        var (w, h, m) = ClockCc.ParseTime(frame);
        return new ClockSet(h, m, w);
    }
}

/// <summary>Asks for the clock.</summary>
public sealed class ClockGet : CcGet<ClockReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Clock;

    /// <inheritdoc/>
    public override byte Command => ClockCc.Get;
}

/// <summary>The clock.</summary>
/// <param name="weekday">Weekday.</param>
/// <param name="hour">Hour (0–23).</param>
/// <param name="minute">Minute (0–59).</param>
public sealed class ClockReport(ClockWeekday weekday, byte hour, byte minute) : CommandClass
{
    /// <summary>Weekday.</summary>
    public ClockWeekday Weekday => weekday;

    /// <summary>Hour.</summary>
    public byte Hour => hour;

    /// <summary>Minute.</summary>
    public byte Minute => minute;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Clock;

    /// <inheritdoc/>
    public override byte Command => ClockCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => ClockCc.WriteTime(writer, weekday, hour, minute);

    internal static ClockReport Parse(CcFrame frame, CcContext context)
    {
        var (w, h, m) = ClockCc.ParseTime(frame);
        return new ClockReport(w, h, m);
    }
}
