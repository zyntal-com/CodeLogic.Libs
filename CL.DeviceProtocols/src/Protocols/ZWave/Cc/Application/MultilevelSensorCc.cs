using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/MultilevelSensorCC.ts (implemented version 11).

/// <summary>Multilevel Sensor CC (0x31): numeric sensors (temperature, humidity, power, ...).</summary>
public static class MultilevelSensorCc
{
    /// <summary>Get Supported Sensor (version 5).</summary>
    public const byte GetSupportedSensor = 0x01;
    /// <summary>Supported Sensor Report (version 5).</summary>
    public const byte SupportedSensorReport = 0x02;
    /// <summary>Get Supported Scale (version 5).</summary>
    public const byte GetSupportedScale = 0x03;
    /// <summary>Get.</summary>
    public const byte Get = 0x04;
    /// <summary>Report.</summary>
    public const byte Report = 0x05;
    /// <summary>Supported Scale Report (version 5).</summary>
    public const byte SupportedScaleReport = 0x06;

    /// <summary>"supportedSensorTypes" (internal).</summary>
    public static ValueId SupportedSensorTypes(byte endpoint = 0) => new(CommandClasses.MultilevelSensor, endpoint, "supportedSensorTypes");

    /// <summary>"supportedScales" of a sensor type (internal).</summary>
    public static ValueId SupportedScales(int sensorType, byte endpoint = 0) =>
        new(CommandClasses.MultilevelSensor, endpoint, "supportedScales", Cch.Key(sensorType));

    /// <summary>The reading of a sensor type; the property is the sensor name (e.g. "Air temperature").</summary>
    public static ValueId SensorValue(int sensorType, byte endpoint = 0) =>
        new(CommandClasses.MultilevelSensor, endpoint, MultilevelSensorTypes.GetName(sensorType));

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.MultilevelSensor, 11, new Dictionary<byte, CcParser>
    {
        [GetSupportedSensor] = (_, _) => new MultilevelSensorGetSupportedSensor(),
        [SupportedSensorReport] = MultilevelSensorSupportedSensorReport.Parse,
        [GetSupportedScale] = MultilevelSensorGetSupportedScale.Parse,
        [Get] = MultilevelSensorGet.Parse,
        [Report] = MultilevelSensorReport.Parse,
        [SupportedScaleReport] = MultilevelSensorSupportedScaleReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        // zwave-js polls with the sensor type and scale stored in the value's metadata; without it the scale of the
        // reading is unknown here, so the first scale (0) is requested; devices answer with their default scale if needed.
        PollValue = id => id.PropertyKey is null && FindType(id.Property) is { } type ? new MultilevelSensorGet(type, 0) : null,
    };

    /// <summary>The sensor type a reading's property stands for, also for types that are not in the table ("UNKNOWN (0x7f)").</summary>
    private static byte? FindType(string property)
    {
        if (MultilevelSensorTypes.FindByName(property) is { } known) return (byte)known.Key;
        const string prefix = "UNKNOWN (0x";
        return property.StartsWith(prefix, StringComparison.Ordinal) && property.EndsWith(')')
            && byte.TryParse(property.AsSpan(prefix.Length, property.Length - prefix.Length - 1), System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out var type)
            ? type
            : null;
    }

    /// <summary>
    /// The scale to request for a sensor type (zwave-js <c>getPreferredSensorScale</c> without user preferences or
    /// the last used scale): the first supported scale, or 0.
    /// </summary>
    public static byte PreferredScale(IReadOnlyList<int>? supportedScales) => (byte)(supportedScales is { Count: > 0 } s ? s[0] : 0);

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            if (ctx.Version >= 5)
            {
                ctx.Log("retrieving supported sensor types...");
                var types = await ctx.GetAsync(new MultilevelSensorGetSupportedSensor(), ct).ConfigureAwait(false);
                if (types.IsFailure)
                {
                    ctx.Log("Querying supported sensor types timed out, skipping interview...");
                    return types.Ok();
                }
                ctx.Log("received supported sensor types: "
                    + string.Join(", ", types.Value!.SupportedSensorTypes.Select(MultilevelSensorTypes.GetName)));
                foreach (var type in types.Value.SupportedSensorTypes)
                {
                    ctx.Log($"querying supported scales for {MultilevelSensorTypes.GetName(type)} sensor");
                    var scales = await ctx.GetAsync(new MultilevelSensorGetSupportedScale((byte)type), ct).ConfigureAwait(false);
                    if (scales.IsFailure)
                    {
                        ctx.Log("Querying supported scales timed out, skipping interview...");
                        return scales.Ok();
                    }
                    ctx.Log("received supported scales: " + string.Join(", ",
                        scales.Value!.SupportedScales.Select(s => (MultilevelSensorTypes.GetScale(type, s) ?? SensorScale.Unknown(s)).Label)));
                }
            }
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            if (ctx.Version <= 4)
            {
                ctx.Log("querying current sensor reading...");
                var r = await ctx.GetAsync(new MultilevelSensorGet(), ct).ConfigureAwait(false);
                if (r.IsSuccess)
                    ctx.Log($"received current sensor reading: {MultilevelSensorTypes.GetName(r.Value!.SensorType)} = {r.Value.Reading}");
                return Result.Success();
            }
            // zwave-js reads this value without an endpoint (so always from the root); the interviewed endpoint is used here.
            var types = Group1Helpers.IntList(ctx.GetValue(SupportedSensorTypes(ctx.EndpointIndex))) ?? [];
            foreach (var type in types)
            {
                ctx.Log($"querying {MultilevelSensorTypes.GetName(type)} sensor reading...");
                var scales = Group1Helpers.IntList(ctx.GetValue(SupportedScales(type, ctx.EndpointIndex)));
                var r = await ctx.GetAsync(new MultilevelSensorGet((byte)type, PreferredScale(scales)), ct).ConfigureAwait(false);
                if (r.IsSuccess)
                    ctx.Log($"received current {MultilevelSensorTypes.GetName(type)} sensor reading: {r.Value!.Reading} {r.Value.ScaleInfo.Unit}");
            }
            return Result.Success();
        }
    }
}

/// <summary>Asks for a sensor reading.</summary>
public sealed class MultilevelSensorGet : CcGet<MultilevelSensorReport>
{
    /// <summary>Asks for the default sensor (version 1–4).</summary>
    public MultilevelSensorGet() { }

    /// <summary>Asks for a sensor type in a scale (version 5).</summary>
    /// <param name="sensorType">The sensor type.</param>
    /// <param name="scale">The scale (0–3).</param>
    public MultilevelSensorGet(byte sensorType, byte scale)
    {
        SensorType = sensorType;
        Scale = scale;
    }

    /// <summary>The requested sensor type.</summary>
    public byte? SensorType { get; }

    /// <summary>The requested scale.</summary>
    public byte? Scale { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSensor;

    /// <inheritdoc/>
    public override byte Command => MultilevelSensorCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        if (SensorType is { } type && Scale is { } scale) writer.Byte(type).Byte((byte)((scale & 0b11) << 3));
    }

    /// <inheritdoc/>
    protected override bool Matches(MultilevelSensorReport report) => SensorType is null || report.SensorType == SensorType;

    internal static MultilevelSensorGet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        return p.Length >= 2 ? new MultilevelSensorGet(p[0], (byte)((p[1] >> 3) & 0b11)) : new MultilevelSensorGet();
    }
}

/// <summary>A sensor reading.</summary>
/// <param name="sensorType">The sensor type.</param>
/// <param name="scale">The scale.</param>
/// <param name="value">The reading.</param>
public sealed class MultilevelSensorReport(byte sensorType, byte scale, double value) : CommandClass
{
    private byte _version = 11;

    /// <summary>The sensor type.</summary>
    public byte SensorType => sensorType;

    /// <summary>The scale.</summary>
    public byte Scale => scale;

    /// <summary>The reading.</summary>
    public double Reading => value;

    /// <summary>The scale definition (an "Unknown" scale when it is not in the table).</summary>
    public SensorScale ScaleInfo => MultilevelSensorTypes.GetScale(sensorType, scale) ?? SensorScale.Unknown(scale);

    /// <summary>
    /// Whether the reading passes zwave-js' measurement validation without stored data: before version 5 the sensor
    /// type and scale must be known. (From version 5 zwave-js checks against the stored supported types and scales,
    /// see <see cref="GetValues(Func{ValueId, object?})"/>.)
    /// </summary>
    public bool IsKnownMeasurement => _version >= 5
        || (MultilevelSensorTypes.Get(sensorType) is not null && MultilevelSensorTypes.GetScale(sensorType, scale) is not null);

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSensor;

    /// <inheritdoc/>
    public override byte Command => MultilevelSensorCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(sensorType).WriteFloatWithScale(value, scale);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() => GetValues(_ => null);

    /// <summary>
    /// The values, with access to stored values for zwave-js' version 5 validation (the sensor type and scale must be
    /// in the stored supported lists, when known). A reading that fails validation reports nothing.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        if (!IsKnownMeasurement) yield break;
        if (_version >= 5)
        {
            if (Group1Helpers.IntList(storedValue(MultilevelSensorCc.SupportedSensorTypes(EndpointIndex))) is { Count: > 0 } types
                && !types.Contains(sensorType)) yield break;
            if (Group1Helpers.IntList(storedValue(MultilevelSensorCc.SupportedScales(sensorType, EndpointIndex))) is { Count: > 0 } scales
                && !scales.Contains(scale)) yield break;
        }
        var name = MultilevelSensorTypes.GetName(sensorType);
        yield return new ValueUpdate(Value(name), value, ValueMetadata.ReadOnlyNumber(name, unit: ScaleInfo.Unit));
    }

    internal static MultilevelSensorReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        var (value, scale, _) = CcEncoding.ReadFloatWithScale(p[1..]);
        return new MultilevelSensorReport(p[0], scale, value) { _version = Group1Helpers.EffectiveVersion(context, frame, 11) };
    }
}

/// <summary>Asks for the supported sensor types (version 5).</summary>
public sealed class MultilevelSensorGetSupportedSensor : CcGet<MultilevelSensorSupportedSensorReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSensor;

    /// <inheritdoc/>
    public override byte Command => MultilevelSensorCc.GetSupportedSensor;
}

/// <summary>The supported sensor types (version 5).</summary>
/// <param name="supportedSensorTypes">The sensor types.</param>
public sealed class MultilevelSensorSupportedSensorReport(IReadOnlyList<int> supportedSensorTypes) : CommandClass
{
    /// <summary>The sensor types.</summary>
    public IReadOnlyList<int> SupportedSensorTypes => supportedSensorTypes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSensor;

    /// <inheritdoc/>
    public override byte Command => MultilevelSensorCc.SupportedSensorReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Bytes(BitMask.Encode(supportedSensorTypes, supportedSensorTypes.Count == 0 ? 1 : supportedSensorTypes.Max()));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedSensorTypes"), supportedSensorTypes);
    }

    internal static MultilevelSensorSupportedSensorReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        return new MultilevelSensorSupportedSensorReport(BitMask.Parse(p));
    }
}

/// <summary>Asks for the supported scales of a sensor type (version 5).</summary>
/// <param name="sensorType">The sensor type.</param>
public sealed class MultilevelSensorGetSupportedScale(byte sensorType) : CcGet<MultilevelSensorSupportedScaleReport>
{
    /// <summary>The sensor type.</summary>
    public byte SensorType => sensorType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSensor;

    /// <inheritdoc/>
    public override byte Command => MultilevelSensorCc.GetSupportedScale;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(sensorType);

    internal static MultilevelSensorGetSupportedScale Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>The supported scales of a sensor type (version 5).</summary>
/// <param name="sensorType">The sensor type.</param>
/// <param name="supportedScales">The scales (0–3).</param>
public sealed class MultilevelSensorSupportedScaleReport(byte sensorType, IReadOnlyList<int> supportedScales) : CommandClass
{
    /// <summary>The sensor type.</summary>
    public byte SensorType => sensorType;

    /// <summary>The scales.</summary>
    public IReadOnlyList<int> SupportedScales => supportedScales;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.MultilevelSensor;

    /// <inheritdoc/>
    public override byte Command => MultilevelSensorCc.SupportedScaleReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(sensorType).Bytes(BitMask.Encode(supportedScales, 4, 0));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedScales", Cch.Key(sensorType)), supportedScales);
    }

    internal static MultilevelSensorSupportedScaleReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var type = r.ReadByte();
        var mask = (byte)(r.ReadByte() & 0b1111);
        return new MultilevelSensorSupportedScaleReport(type, BitMask.Parse([mask], 0));
    }
}
