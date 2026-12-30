using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/AlarmSensorCC.ts (implemented version 1).

/// <summary>Alarm sensor types.</summary>
public enum AlarmSensorType : byte
{
    /// <summary>General purpose.</summary>
    GeneralPurpose = 0x00,
    /// <summary>Smoke.</summary>
    Smoke = 0x01,
    /// <summary>CO.</summary>
    CO = 0x02,
    /// <summary>CO2.</summary>
    CO2 = 0x03,
    /// <summary>Heat.</summary>
    Heat = 0x04,
    /// <summary>Water leak.</summary>
    WaterLeak = 0x05,
    /// <summary>Any (only in Get).</summary>
    Any = 0xFF,
}

/// <summary>Alarm Sensor CC (0x9C): legacy alarm sensors, superseded by Notification CC.</summary>
public static class AlarmSensorCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x01;
    /// <summary>Report.</summary>
    public const byte Report = 0x02;
    /// <summary>Supported Get.</summary>
    public const byte SupportedGet = 0x03;
    /// <summary>Supported Report.</summary>
    public const byte SupportedReport = 0x04;

    /// <summary>"state" for a sensor type.</summary>
    public static ValueId State(AlarmSensorType type, byte endpoint = 0) => new(CommandClasses.AlarmSensor, endpoint, "state", Cch.Key((int)type));
    /// <summary>"severity" for a sensor type.</summary>
    public static ValueId Severity(AlarmSensorType type, byte endpoint = 0) => new(CommandClasses.AlarmSensor, endpoint, "severity", Cch.Key((int)type));
    /// <summary>"duration" for a sensor type.</summary>
    public static ValueId DurationValue(AlarmSensorType type, byte endpoint = 0) => new(CommandClasses.AlarmSensor, endpoint, "duration", Cch.Key((int)type));
    /// <summary>"supportedSensorTypes" (internal): the supported types as <c>int[]</c>.</summary>
    public static ValueId SupportedSensorTypes(byte endpoint = 0) => new(CommandClasses.AlarmSensor, endpoint, "supportedSensorTypes");

    /// <summary>The zwave-js name of a sensor type (e.g. "Water Leak"), or "unknown (0xNN)".</summary>
    public static string TypeName(AlarmSensorType type) => type switch
    {
        AlarmSensorType.GeneralPurpose => "General Purpose",
        AlarmSensorType.Smoke => "Smoke",
        AlarmSensorType.CO => "CO",
        AlarmSensorType.CO2 => "CO2",
        AlarmSensorType.Heat => "Heat",
        AlarmSensorType.WaterLeak => "Water Leak",
        AlarmSensorType.Any => "Any",
        _ => $"unknown (0x{(byte)type:x2})",
    };

    /// <summary>Metadata of "state" for a sensor type.</summary>
    public static ValueMetadata StateMetadata(AlarmSensorType type) =>
        ValueMetadata.ReadOnlyBoolean($"{TypeName(type)} state") with { Description = "Whether the alarm is active" };

    /// <summary>Metadata of "severity" for a sensor type.</summary>
    public static ValueMetadata SeverityMetadata(AlarmSensorType type) => ValueMetadata.ReadOnlyNumber($"{TypeName(type)} severity", 1, 100, "%");

    /// <summary>Metadata of "duration" for a sensor type.</summary>
    public static ValueMetadata DurationMetadata(AlarmSensorType type) =>
        ValueMetadata.ReadOnlyNumber($"{TypeName(type)} duration", unit: "s") with { Description = "For how long the alarm should be active" };

    /// <summary>The definition (read-only: no set-value or poll API, like zwave-js).</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.AlarmSensor, 1, new Dictionary<byte, CcParser>
    {
        [Get] = (f, _) => new AlarmSensorGet((AlarmSensorType)f.Reader().ReadByte()),
        [Report] = AlarmSensorReport.Parse,
        [SupportedGet] = (_, _) => new AlarmSensorSupportedGet(),
        [SupportedReport] = AlarmSensorSupportedReport.Parse,
    })
    {
        Interviewer = new AlarmSensorInterviewer(),
    };

    private static bool IsKnownType(int type) => type is >= 0 and <= 5 or 0xFF;

    private sealed class AlarmSensorInterviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            // Skip the interview in favor of Notification CC V2+ (V1 does not tell the supported types)
            if (ctx.Supports(CommandClasses.Notification) && ctx.VersionOf(CommandClasses.Notification) >= 2)
            {
                ctx.Log("skipping interview because Notification CC is supported...");
                return Result.Success();
            }

            ctx.Log("querying supported sensor types...");
            var supported = await ctx.GetAsync(new AlarmSensorSupportedGet(), ct).ConfigureAwait(false);
            if (supported.IsFailure)
            {
                ctx.Log("Querying supported sensor types timed out, skipping interview...");
                return Result.Success();
            }
            ctx.Log($"received supported sensor types: {string.Join(", ", supported.Value!.SupportedSensorTypes.Select(TypeName))}");
            // Create metadata for each sensor type (persistValues of the supported report)
            foreach (var type in supported.Value.SupportedSensorTypes) EnsureMetadata(ctx, type);

            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var types = ctx.GetValue(SupportedSensorTypes(ctx.EndpointIndex)) as IEnumerable<int> ?? [];
            foreach (var t in types.ToArray())
            {
                // Some devices report invalid sensor types
                if (!IsKnownType(t)) continue;
                var type = (AlarmSensorType)t;
                ctx.Log($"querying current value for {TypeName(type)}...");
                var resp = await ctx.GetAsync(new AlarmSensorGet(type), ct).ConfigureAwait(false);
                if (resp.IsSuccess)
                    ctx.Log($"received current value for {TypeName(type)}: state {resp.Value!.State}, severity {resp.Value.Severity}, duration {resp.Value.Duration}");
            }
            return Result.Success();
        }

        private static void EnsureMetadata(ICcInterviewContext ctx, AlarmSensorType type)
        {
            ctx.SetMetadata(State(type, ctx.EndpointIndex), StateMetadata(type));
            ctx.SetMetadata(Severity(type, ctx.EndpointIndex), SeverityMetadata(type));
            ctx.SetMetadata(DurationValue(type, ctx.EndpointIndex), DurationMetadata(type));
        }
    }
}

/// <summary>Asks for the state of a sensor type.</summary>
/// <param name="sensorType">The type (<see cref="AlarmSensorType.Any"/> for any).</param>
public sealed class AlarmSensorGet(AlarmSensorType sensorType = AlarmSensorType.Any) : CcGet<AlarmSensorReport>
{
    /// <summary>The requested type.</summary>
    public AlarmSensorType SensorType => sensorType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AlarmSensor;

    /// <inheritdoc/>
    public override byte Command => AlarmSensorCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)sensorType);

    /// <inheritdoc/>
    protected override bool Matches(AlarmSensorReport report) => sensorType == AlarmSensorType.Any || report.SensorType == sensorType;
}

/// <summary>The state of a sensor type.</summary>
/// <param name="sensorType">The type.</param>
/// <param name="state">Whether the alarm is active.</param>
/// <param name="severity">Severity 1–100 %, when given.</param>
/// <param name="duration">How long the alarm is active in seconds (null for 0).</param>
public sealed class AlarmSensorReport(AlarmSensorType sensorType, bool state, int? severity = null, int? duration = null) : CommandClass
{
    /// <summary>The type.</summary>
    public AlarmSensorType SensorType => sensorType;

    /// <summary>Whether the alarm is active.</summary>
    public bool State => state;

    /// <summary>Severity in %.</summary>
    public int? Severity => severity;

    /// <summary>Duration in seconds.</summary>
    public int? Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AlarmSensor;

    /// <inheritdoc/>
    public override byte Command => AlarmSensorCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(0).Byte((byte)sensorType).Byte(state ? (byte)(severity ?? 0xFF) : (byte)0).UInt16((ushort)(duration ?? 0));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var e = EndpointIndex;
        yield return new ValueUpdate(AlarmSensorCc.State(sensorType, e), state, AlarmSensorCc.StateMetadata(sensorType));
        yield return new ValueUpdate(AlarmSensorCc.Severity(sensorType, e), severity, AlarmSensorCc.SeverityMetadata(sensorType));
        yield return new ValueUpdate(AlarmSensorCc.DurationValue(sensorType, e), duration, AlarmSensorCc.DurationMetadata(sensorType));
    }

    internal static AlarmSensorReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        if (r.Remaining < 5) throw new PayloadTooShortException(5, r.Remaining);
        var sourceNodeId = r.ReadByte();
        var type = r.ReadByte();
        if (type == 0xFF) throw new ArgumentException("Invalid sensor type.");
        // Reports forwarded on behalf of another node cannot be verified and are ignored
        if (sourceNodeId != 0 && sourceNodeId != frame.NodeId)
            throw new ArgumentException($"Ignoring Alarm Sensor Report forwarded on behalf of node {sourceNodeId}");
        var level = r.ReadByte();
        var duration = r.ReadUInt16();
        return new AlarmSensorReport((AlarmSensorType)type, level > 0, level is > 0 and <= 0x64 ? level : null, duration == 0 ? null : duration);
    }
}

/// <summary>Asks for the supported sensor types.</summary>
public sealed class AlarmSensorSupportedGet : CcGet<AlarmSensorSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AlarmSensor;

    /// <inheritdoc/>
    public override byte Command => AlarmSensorCc.SupportedGet;
}

/// <summary>The supported sensor types.</summary>
/// <param name="supportedSensorTypes">The types.</param>
public sealed class AlarmSensorSupportedReport(IReadOnlyList<AlarmSensorType> supportedSensorTypes) : CommandClass
{
    /// <summary>The types.</summary>
    public IReadOnlyList<AlarmSensorType> SupportedSensorTypes => supportedSensorTypes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AlarmSensor;

    /// <inheritdoc/>
    public override byte Command => AlarmSensorCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        // Any is not a valid sensor type for the bit mask
        var types = supportedSensorTypes.Where(t => t != AlarmSensorType.Any).Select(t => (int)t).ToList();
        var mask = BitMask.Encode(types, types.Count == 0 ? 0 : types.Max(), 0);
        writer.Byte((byte)mask.Length).Bytes(mask);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(AlarmSensorCc.SupportedSensorTypes(EndpointIndex), supportedSensorTypes.Select(t => (int)t).ToArray());
    }

    internal static AlarmSensorSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var length = r.ReadByte();
        var mask = r.ReadBytes(length);
        return new AlarmSensorSupportedReport([.. BitMask.Parse(mask, 0).Select(t => (AlarmSensorType)t)]);
    }
}
