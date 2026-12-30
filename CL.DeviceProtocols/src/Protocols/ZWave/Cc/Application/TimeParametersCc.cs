using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/TimeParametersCC.ts (implemented version 1).

/// <summary>Time Parameters CC (0x8B): the node's date and time.</summary>
/// <remarks>
/// Nodes that can neither ask for the time zone (controlling Time CC) nor be told it (supporting Time CC V2) are
/// sent local time instead of UTC (zwave-js GH#311). The device-config override <c>useUTCInTimeParametersCC</c> is
/// not ported.
/// </remarks>
public static class TimeParametersCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;

    /// <summary>"dateAndTime".</summary>
    public static ValueId DateAndTime(byte endpoint = 0) => new(CommandClasses.TimeParameters, endpoint, "dateAndTime");

    /// <summary>Metadata of "dateAndTime".</summary>
    public static ValueMetadata DateAndTimeMetadata { get; } = new() { Kind = ValueKind.Any, Label = "Date and Time", Writeable = true };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.TimeParameters, 1, new Dictionary<byte, CcParser>
    {
        [Set] = TimeParametersSet.Parse,
        [Get] = (_, _) => new TimeParametersGet(),
        [Report] = TimeParametersReport.Parse,
    })
    {
        Interviewer = new TimeParametersInterviewer(),
        SetValue = (id, value, _) => id.Property == "dateAndTime"
            ? new TimeParametersSet(value switch
            {
                DateTimeOffset o => o,
                DateTime d => new DateTimeOffset(d.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : d),
                _ => throw new ArgumentException($"Expected a date, got {value?.GetType().Name ?? "null"}."),
            })
            : null,
        PollValue = id => id.Property == "dateAndTime" ? new TimeParametersGet() : null,
    };

    /// <summary>
    /// Whether a node expects local time instead of UTC: true unless it controls Time CC (V1+) or supports Time CC V2+.
    /// </summary>
    /// <param name="timeCcVersion">The node's Time CC version (0: not supported).</param>
    /// <param name="controlsTimeCc">Whether it controls Time CC.</param>
    /// <param name="supportsTimeCc">Whether it supports Time CC.</param>
    public static bool ShouldUseLocalTime(byte timeCcVersion, bool controlsTimeCc, bool supportsTimeCc) =>
        !((timeCcVersion >= 1 && controlsTimeCc) || (timeCcVersion >= 2 && supportsTimeCc));

    /// <summary>
    /// Whether date and time of a node are local time, as far as the context tells: true below Time CC version 2 (whether the
    /// node controls Time CC is not known here).
    /// </summary>
    internal static bool UsesLocalTime(CcContext context, ushort nodeId, byte endpoint) =>
        !context.GetQuirks(nodeId).ClockIsUtc && context.GetSupportedVersion(nodeId, endpoint, CommandClasses.Time) < 2;

    internal static DateTimeOffset ParseDate(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var year = r.ReadUInt16();
        var month = r.ReadByte();
        var day = r.ReadByte();
        var hour = r.ReadByte();
        var minute = r.ReadByte();
        var second = r.ReadByte();
        if (month is < 1 or > 12 || day is < 1 or > 31 || hour > 23 || minute > 59 || second > 59)
            throw new ArgumentException("Invalid date and time.");
        // Like JS Date.UTC: an out-of-range day rolls over into the next month.
        var date = new DateTime(year, month, 1, hour, minute, second).AddDays(day - 1);
        return UsesLocalTime(context, frame.NodeId, frame.EndpointIndex)
            ? new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Local)).ToUniversalTime()
            : new DateTimeOffset(date, TimeSpan.Zero);
    }

    internal static void WriteDate(PayloadWriter writer, DateTimeOffset value, bool local)
    {
        var d = local ? value.ToLocalTime().DateTime : value.UtcDateTime;
        writer.UInt16((ushort)d.Year).Byte((byte)d.Month).Byte((byte)d.Day).Byte((byte)d.Hour).Byte((byte)d.Minute).Byte((byte)d.Second);
    }

    private sealed class TimeParametersInterviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            // Synchronize the node's time
            ctx.Log("setting current time...");
            var local = !ctx.CcContext.GetQuirks(ctx.NodeId).ClockIsUtc && ShouldUseLocalTime(ctx.VersionOf(CommandClasses.Time), ctx.Controls(CommandClasses.Time), ctx.Supports(CommandClasses.Time));
            return await ctx.SendAsync(new TimeParametersSet(DateTimeOffset.Now, local), ct).ConfigureAwait(false);
        }
    }
}

/// <summary>Sets date and time.</summary>
/// <param name="dateAndTime">The instant.</param>
/// <param name="useLocalTime">
/// Send local time instead of UTC. When null it is decided while serializing from the node's Time CC version
/// (local below V2; whether the node controls Time CC is not known there).
/// </param>
public sealed class TimeParametersSet(DateTimeOffset dateAndTime, bool? useLocalTime = null) : CommandClass
{
    /// <summary>The instant.</summary>
    public DateTimeOffset DateAndTime => dateAndTime;

    /// <summary>Whether local time is sent (null: decided while serializing).</summary>
    public bool? UseLocalTime => useLocalTime;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.TimeParameters;

    /// <inheritdoc/>
    public override byte Command => TimeParametersCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        TimeParametersCc.WriteDate(writer, dateAndTime, useLocalTime ?? TimeParametersCc.UsesLocalTime(context, NodeId, EndpointIndex));

    internal static TimeParametersSet Parse(CcFrame frame, CcContext context) => new(TimeParametersCc.ParseDate(frame, context));
}

/// <summary>Asks for date and time.</summary>
public sealed class TimeParametersGet : CcGet<TimeParametersReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.TimeParameters;

    /// <inheritdoc/>
    public override byte Command => TimeParametersCc.Get;
}

/// <summary>
/// Date and time. The fields are UTC when the node supports Time CC version 2 and local time otherwise, like in
/// <see cref="TimeParametersSet"/>.
/// </summary>
/// <param name="dateAndTime">The instant.</param>
public sealed class TimeParametersReport(DateTimeOffset dateAndTime) : CommandClass
{
    /// <summary>The instant.</summary>
    public DateTimeOffset DateAndTime => dateAndTime;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.TimeParameters;

    /// <inheritdoc/>
    public override byte Command => TimeParametersCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        TimeParametersCc.WriteDate(writer, dateAndTime, TimeParametersCc.UsesLocalTime(context, NodeId, EndpointIndex));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("dateAndTime"), dateAndTime, TimeParametersCc.DateAndTimeMetadata);
    }

    internal static TimeParametersReport Parse(CcFrame frame, CcContext context) => new(TimeParametersCc.ParseDate(frame, context));
}
