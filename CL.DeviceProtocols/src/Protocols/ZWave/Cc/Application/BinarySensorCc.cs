using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/BinarySensorCC.ts (implemented version 2).

/// <summary>Binary Sensor CC (0x30): on/off sensors (motion, door/window, ...).</summary>
public static class BinarySensorCc
{
    /// <summary>Supported Get (version 2).</summary>
    public const byte SupportedGet = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Supported Report (version 2).</summary>
    public const byte SupportedReport = 0x04;

    /// <summary>Sensor type "Any" (0xFF).</summary>
    public const byte AnyType = 0xFF;

    private static readonly Dictionary<int, string> TypeNames = new()
    {
        [0x01] = "General Purpose",
        [0x02] = "Smoke",
        [0x03] = "CO",
        [0x04] = "CO2",
        [0x05] = "Heat",
        [0x06] = "Water",
        [0x07] = "Freeze",
        [0x08] = "Tamper",
        [0x09] = "Aux",
        [0x0A] = "Door/Window",
        [0x0B] = "Tilt",
        [0x0C] = "Motion",
        [0x0D] = "Glass Break",
        [0xFF] = "Any",
    };

    /// <summary>The sensor types and their names (zwave-js <c>BinarySensorType</c>).</summary>
    public static IReadOnlyDictionary<int, string> SensorTypes => TypeNames;

    /// <summary>The name of a sensor type, also the property of its state value (e.g. "Motion").</summary>
    public static string TypeName(int sensorType) => TypeNames.GetValueOrDefault(sensorType) ?? $"unknown ({Group1Helpers.Hex(sensorType)})";

    /// <summary>"supportedSensorTypes" (internal).</summary>
    public static ValueId SupportedSensorTypes(byte endpoint = 0) => new(CommandClasses.BinarySensor, endpoint, "supportedSensorTypes");

    /// <summary>The state of a sensor type; the property is the type name.</summary>
    public static ValueId State(int sensorType, byte endpoint = 0) => new(CommandClasses.BinarySensor, endpoint, TypeName(sensorType));

    /// <summary>Metadata of a state value.</summary>
    public static ValueMetadata StateMetadata(int sensorType) => ValueMetadata.ReadOnlyBoolean($"Sensor state ({TypeName(sensorType)})");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.BinarySensor, 2, new Dictionary<byte, CcParser>
    {
        [SupportedGet] = (_, _) => new BinarySensorSupportedGet(),
        [Get] = BinarySensorGet.Parse,
        [Report] = BinarySensorReport.Parse,
        [SupportedReport] = BinarySensorSupportedReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        PollValue = id => FindType(id.Property) is { } type ? new BinarySensorGet(type) : null,
        // zwave-js prefers the "Any" state or the lowest stored sensor type; without the value DB the "Any" state is used.
        MapBasicValue = (endpoint, value) => [new ValueUpdate(State(AnyType, endpoint), value > 0, StateMetadata(AnyType))],
    };

    /// <summary>
    /// Maps a Basic CC value onto this CC (zwave-js <c>setMappedBasicValue</c>): onto the "Any" state when the endpoint has
    /// one, else onto its lowest known sensor type, so no extra "Any" sensor appears. Without either, "Any" is used.
    /// </summary>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="value">The Basic value.</param>
    /// <param name="hasMetadata">Whether the node has metadata for a value.</param>
    public static ValueUpdate MapBasic(byte endpoint, int value, Func<ValueId, bool> hasMetadata)
    {
        ArgumentNullException.ThrowIfNull(hasMetadata);
        int type = AnyType;
        if (!hasMetadata(State(AnyType, endpoint)))
            type = TypeNames.Keys.Order().Where(t => hasMetadata(State(t, endpoint))).Cast<int?>().FirstOrDefault() ?? AnyType;
        return new ValueUpdate(State(type, endpoint), value > 0, StateMetadata(type));
    }

    private static byte? FindType(string property)
    {
        foreach (var (type, name) in TypeNames)
            if (name == property) return (byte)type;
        return null;
    }

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            if (ctx.Version >= 2)
            {
                ctx.Log("querying supported sensor types...");
                var supported = await ctx.GetAsync(new BinarySensorSupportedGet(), ct).ConfigureAwait(false);
                if (supported.IsFailure)
                {
                    ctx.Log("Querying supported sensor types timed out, skipping interview...");
                    return supported.Ok();
                }
                ctx.Log($"received supported sensor types: {string.Join(", ", supported.Value!.SupportedSensorTypes.Select(TypeName))}");
            }
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            if (ctx.Version == 1)
            {
                ctx.Log("querying current value...");
                var r = await ctx.GetAsync(new BinarySensorGet(), ct).ConfigureAwait(false);
                if (r.IsSuccess) ctx.Log($"received current value: {r.Value!.State}");
                return Result.Success();
            }
            var types = Group1Helpers.IntList(ctx.GetValue(SupportedSensorTypes(ctx.EndpointIndex))) ?? [];
            foreach (var type in types)
            {
                if (!TypeNames.ContainsKey(type)) continue;
                ctx.Log($"querying current value for {TypeName(type)}...");
                var r = await ctx.GetAsync(new BinarySensorGet((byte)type), ct).ConfigureAwait(false);
                if (r.IsSuccess) ctx.Log($"received current value for {TypeName(type)}: {r.Value!.State}");
            }
            return Result.Success();
        }
    }
}

/// <summary>Asks for a sensor state.</summary>
/// <param name="sensorType">The sensor type (version 2); null or <see cref="BinarySensorCc.AnyType"/> for any.</param>
public sealed class BinarySensorGet(byte? sensorType = null) : CcGet<BinarySensorReport>
{
    /// <summary>The requested sensor type.</summary>
    public byte? SensorType => sensorType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BinarySensor;

    /// <inheritdoc/>
    public override byte Command => BinarySensorCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(sensorType ?? BinarySensorCc.AnyType);

    /// <inheritdoc/>
    protected override bool Matches(BinarySensorReport report) =>
        sensorType is null or BinarySensorCc.AnyType || report.SensorType == sensorType || report.SensorType == BinarySensorCc.AnyType;

    internal static BinarySensorGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().TryReadByte());
}

/// <summary>A sensor state.</summary>
/// <param name="value">Whether the sensor is triggered.</param>
/// <param name="sensorType">The sensor type (version 2; "Any" in version 1).</param>
public sealed class BinarySensorReport(bool value, byte sensorType = BinarySensorCc.AnyType) : CommandClass
{
    private byte _version = 2;

    /// <summary>Whether the sensor is triggered.</summary>
    public bool State => value;

    /// <summary>The sensor type.</summary>
    public byte SensorType => sensorType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BinarySensor;

    /// <inheritdoc/>
    public override byte Command => BinarySensorCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(value ? (byte)0xFF : (byte)0x00).Byte(sensorType);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() => GetValues(_ => null);

    /// <summary>
    /// The values, with access to stored values: a report for "Any" is stored under the first supported sensor type
    /// (zwave-js <c>persistValues</c>). <see cref="GetValues()"/> uses no stored values.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        int type = _version >= 2 ? sensorType : BinarySensorCc.AnyType;
        if (type == BinarySensorCc.AnyType
            && Group1Helpers.IntList(storedValue(BinarySensorCc.SupportedSensorTypes(EndpointIndex))) is { Count: > 0 } supported)
            type = supported[0];
        yield return new ValueUpdate(BinarySensorCc.State(type, EndpointIndex), value, BinarySensorCc.StateMetadata(type));
    }

    internal static BinarySensorReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var value = r.ReadByte() == 0xFF;
        byte type = BinarySensorCc.AnyType;
        if (r.TryReadByte() is { } t)
        {
            if (!BinarySensorCc.SensorTypes.ContainsKey(t)) throw new ArgumentException($"Unknown binary sensor type {Group1Helpers.Hex(t)}.");
            type = t;
        }
        return new BinarySensorReport(value, type) { _version = Group1Helpers.EffectiveVersion(context, frame, 2) };
    }
}

/// <summary>Asks for the supported sensor types (version 2).</summary>
public sealed class BinarySensorSupportedGet : CcGet<BinarySensorSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BinarySensor;

    /// <inheritdoc/>
    public override byte Command => BinarySensorCc.SupportedGet;
}

/// <summary>The supported sensor types (version 2).</summary>
/// <param name="supportedSensorTypes">The sensor types.</param>
public sealed class BinarySensorSupportedReport(IReadOnlyList<int> supportedSensorTypes) : CommandClass
{
    /// <summary>The sensor types.</summary>
    public IReadOnlyList<int> SupportedSensorTypes => supportedSensorTypes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BinarySensor;

    /// <inheritdoc/>
    public override byte Command => BinarySensorCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var types = supportedSensorTypes.Where(t => t != BinarySensorCc.AnyType).ToList();
        writer.Bytes(BitMask.Encode(types, types.Count == 0 ? 0 : types.Max(), 0));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedSensorTypes"), supportedSensorTypes);
    }

    internal static BinarySensorSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var payload = frame.Payload.Span;
        if (payload.Length < 1) throw new PayloadTooShortException(1, 0);
        return new BinarySensorSupportedReport(BitMask.Parse(payload, 0).Where(t => t != 0).ToList());
    }
}
