using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/HumidityControlSetpointCC.ts (implemented version 2).

/// <summary>Humidity Control Setpoint CC (0x64): target humidity per setpoint type.</summary>
public static class HumidityControlSetpointCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Supported Get.</summary>
    public const byte SupportedGet = 0x04;
    /// <summary>Supported Report.</summary>
    public const byte SupportedReport = 0x05;
    /// <summary>Scale Supported Get.</summary>
    public const byte ScaleSupportedGet = 0x06;
    /// <summary>Scale Supported Report.</summary>
    public const byte ScaleSupportedReport = 0x07;
    /// <summary>Capabilities Get.</summary>
    public const byte CapabilitiesGet = 0x08;
    /// <summary>Capabilities Report.</summary>
    public const byte CapabilitiesReport = 0x09;

    /// <summary>Setpoint type names as zwave-js <c>HumidityControlSetpointType</c>.</summary>
    public static IReadOnlyDictionary<int, string> TypeNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "N/A",
        [0x01] = "Humidifier",
        [0x02] = "De-humidifier",
        [0x03] = "Auto",
    };

    /// <summary>"supportedSetpointTypes" (internal).</summary>
    public static ValueId SupportedSetpointTypes(byte endpoint = 0) => new(CommandClasses.HumidityControlSetpoint, endpoint, "supportedSetpointTypes");
    /// <summary>"setpoint" for a setpoint type.</summary>
    public static ValueId Setpoint(int setpointType, byte endpoint = 0) => new(CommandClasses.HumidityControlSetpoint, endpoint, "setpoint", Cch.Key(setpointType));
    /// <summary>"setpointScale" for a setpoint type: the scale the device reported, used when setting.</summary>
    public static ValueId SetpointScale(int setpointType, byte endpoint = 0) => new(CommandClasses.HumidityControlSetpoint, endpoint, "setpointScale", Cch.Key(setpointType));

    /// <summary>"setpointMin" for a setpoint type (internal): the lowest value of the capabilities.</summary>
    /// <remarks>
    /// zwave-js keeps the range only in the metadata of "setpoint". Storing it lets every report rebuild that metadata,
    /// also after a restart from the network cache.
    /// </remarks>
    public static ValueId SetpointMin(int setpointType, byte endpoint = 0) => new(CommandClasses.HumidityControlSetpoint, endpoint, "setpointMin", Cch.Key(setpointType));
    /// <summary>"setpointMax" for a setpoint type (internal): the highest value of the capabilities.</summary>
    public static ValueId SetpointMax(int setpointType, byte endpoint = 0) => new(CommandClasses.HumidityControlSetpoint, endpoint, "setpointMax", Cch.Key(setpointType));
    /// <summary>"supportedScales" for a setpoint type (internal): the states of its "setpointScale".</summary>
    public static ValueId SupportedScales(int setpointType, byte endpoint = 0) => new(CommandClasses.HumidityControlSetpoint, endpoint, "supportedScales", Cch.Key(setpointType));

    /// <summary>Metadata of a setpoint value.</summary>
    public static ValueMetadata SetpointMetadata(int setpointType, string? unit = null, double? min = null, double? max = null) =>
        ValueMetadata.Number($"Setpoint ({Sg2.Name(TypeNames, setpointType)})", min, max, unit);

    /// <summary>Metadata of a setpoint scale value, optionally with the supported scales as states (key → unit).</summary>
    public static ValueMetadata SetpointScaleMetadata(int setpointType, IEnumerable<int>? supportedScales = null)
    {
        var meta = ValueMetadata.ReadOnlyNumber($"Setpoint scale ({Sg2.Name(TypeNames, setpointType)})", 0, 255);
        if (supportedScales is null) return meta;
        var states = new Dictionary<long, string>();
        foreach (var s in supportedScales)
            if (Sg2.Scale(Sg2.HumidityScales, s).Unit is { } unit) states[s] = unit;
        return meta with { States = states };
    }

    /// <summary>The unit of a humidity scale ("" when unknown).</summary>
    public static string ScaleUnit(int scale) => Sg2.Scale(Sg2.HumidityScales, scale).Unit ?? "";

    /// <summary>The definition.</summary>
    /// <remarks>
    /// <see cref="CcDefinition.SetValue"/> accepts a number, sent in the scale the device last reported for the setpoint
    /// ("setpointScale"; percent when none is known), or a <see cref="HumidityControlSetpointValue"/> with its own scale.
    /// </remarks>
    public static CcDefinition Definition { get; } = new(CommandClasses.HumidityControlSetpoint, 2, new Dictionary<byte, CcParser>
    {
        [Set] = HumidityControlSetpointSet.Parse,
        [Get] = HumidityControlSetpointGet.Parse,
        [Report] = HumidityControlSetpointReport.Parse,
        [SupportedGet] = (_, _) => new HumidityControlSetpointSupportedGet(),
        [SupportedReport] = HumidityControlSetpointSupportedReport.Parse,
        [ScaleSupportedGet] = HumidityControlSetpointScaleSupportedGet.Parse,
        [ScaleSupportedReport] = HumidityControlSetpointScaleSupportedReport.Parse,
        [CapabilitiesGet] = HumidityControlSetpointCapabilitiesGet.Parse,
        [CapabilitiesReport] = HumidityControlSetpointCapabilitiesReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, options) =>
        {
            if (id.Property != "setpoint") return null;
            var type = id.KeyAsInt() ?? throw new ArgumentException("\"setpoint\" must be further specified by a numeric property key");
            return value is HumidityControlSetpointValue v
                ? new HumidityControlSetpointSet((byte)type, v.Value, v.Scale)
                : new HumidityControlSetpointSet((byte)type, Cch.ToNumber(value),
                    (byte)(Sg2.Number(Sg2.Stored(options, SetpointScale(type, id.Endpoint))) ?? 0));
        },
        PollValue = id =>
        {
            if (id.Property != "setpoint") return null;
            var type = id.KeyAsInt() ?? throw new ArgumentException("\"setpoint\" must be further specified by a numeric property key");
            return new HumidityControlSetpointGet((byte)type);
        },
    };

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("retrieving supported setpoint types...");
            var resp = await ctx.GetAsync(new HumidityControlSetpointSupportedGet(), ct).ConfigureAwait(false);
            if (resp.IsFailure)
            {
                ctx.Log("Querying supported setpoint types timed out, skipping interview...");
                return resp.Ok();
            }
            var types = resp.Value!.SupportedSetpointTypes;
            ctx.Log("received supported setpoint types: " + string.Join(", ", types.Select(t => Sg2.Name(TypeNames, t))));

            foreach (var type in types)
            {
                var name = Sg2.Name(TypeNames, type);
                ctx.Log($"retrieving capabilities for setpoint {name}...");
                var scales = await ctx.GetAsync(new HumidityControlSetpointScaleSupportedGet((byte)type), ct).ConfigureAwait(false);
                if (scales.IsSuccess)
                {
                    var supported = scales.Value!.SupportedScales;
                    ctx.Log($"received supported scales for setpoint {name}: " + string.Join(", ", supported.Select(s =>
                    {
                        var (label, unit) = Sg2.Scale(Sg2.HumidityScales, s);
                        return $"{s} {unit} - {label}";
                    })));
                    ctx.SetMetadata(SetpointScale(type, ctx.EndpointIndex), SetpointScaleMetadata(type, supported));
                    ctx.SetValue(SupportedScales(type, ctx.EndpointIndex), supported); // the report does not name the type
                }
                var caps = await ctx.GetAsync(new HumidityControlSetpointCapabilitiesGet((byte)type), ct).ConfigureAwait(false);
                if (caps.IsSuccess)
                {
                    var c = caps.Value!;
                    ctx.Log($"received capabilities for setpoint {name}: minimum value: {c.MinValue} {ScaleUnit(c.MinValueScale)}, maximum value: {c.MaxValue} {ScaleUnit(c.MaxValueScale)}");
                    // HumidityControlSetpointCCCapabilitiesReport.persistValues: predefine the metadata.
                    ctx.SetMetadata(Setpoint(c.Type, ctx.EndpointIndex), c.SetpointMetadata());
                }
            }

            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var types = ctx.GetValue(SupportedSetpointTypes(ctx.EndpointIndex)) as IEnumerable<int> ?? [];
            foreach (var type in types.ToArray())
            {
                var name = Sg2.Name(TypeNames, type);
                ctx.Log($"querying current value of setpoint {name}...");
                var setpoint = await ctx.GetAsync(new HumidityControlSetpointGet((byte)type), ct).ConfigureAwait(false);
                if (setpoint.IsSuccess && setpoint.Value!.Type != 0)
                    ctx.Log($"received current value of setpoint {name}: {setpoint.Value.SetpointValue} {ScaleUnit(setpoint.Value.Scale)}");
            }
            return Result.Success();
        }
    }
}

/// <summary>A humidity setpoint value with the scale to send it in (0 = percent, 1 = g/m³), for <see cref="CcDefinition.SetValue"/>.</summary>
/// <param name="Value">The value.</param>
/// <param name="Scale">The scale.</param>
public readonly record struct HumidityControlSetpointValue(double Value, byte Scale);

/// <summary>Sets a setpoint.</summary>
/// <param name="setpointType">The setpoint type (see <see cref="HumidityControlSetpointCc.TypeNames"/>).</param>
/// <param name="value">The value.</param>
/// <param name="scale">The scale (0 = percent, 1 = g/m³).</param>
public sealed class HumidityControlSetpointSet(byte setpointType, double value, byte scale) : CommandClass
{
    /// <summary>The setpoint type.</summary>
    public byte SetpointType => setpointType;

    /// <summary>The value.</summary>
    public double SetpointValue => value;

    /// <summary>The scale.</summary>
    public byte Scale => scale;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlSetpoint;

    /// <inheritdoc/>
    public override byte Command => HumidityControlSetpointCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(setpointType & 0x0F)).WriteFloatWithScale(value, scale);

    internal static HumidityControlSetpointSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        var (v, s, _) = CcEncoding.ReadFloatWithScale(p[1..]);
        return new HumidityControlSetpointSet((byte)(p[0] & 0x0F), v, s);
    }
}

/// <summary>Asks for a setpoint.</summary>
/// <param name="setpointType">The setpoint type.</param>
public sealed class HumidityControlSetpointGet(byte setpointType) : CcGet<HumidityControlSetpointReport>
{
    /// <summary>The setpoint type.</summary>
    public byte SetpointType => setpointType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlSetpoint;

    /// <inheritdoc/>
    public override byte Command => HumidityControlSetpointCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(setpointType & 0x0F));

    /// <inheritdoc/>
    protected override bool Matches(HumidityControlSetpointReport report) => report.Type == setpointType;

    internal static HumidityControlSetpointGet Parse(CcFrame frame, CcContext context) => new((byte)(frame.Reader().ReadByte() & 0x0F));
}

/// <summary>A setpoint. Type 0 (N/A) means the requested type is not supported.</summary>
/// <param name="type">The setpoint type.</param>
/// <param name="value">The value.</param>
/// <param name="scale">The scale (0 = percent, 1 = g/m³).</param>
public sealed class HumidityControlSetpointReport(byte type, double value, byte scale) : CommandClass
{
    /// <summary>The setpoint type.</summary>
    public byte Type => type;

    /// <summary>The value.</summary>
    public double SetpointValue => value;

    /// <summary>The scale.</summary>
    public byte Scale => scale;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlSetpoint;

    /// <inheritdoc/>
    public override byte Command => HumidityControlSetpointCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(type & 0x0F)).WriteFloatWithScale(value, scale);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        // zwave-js stores even type N/A; a value for "setpoint 0" has no meaning, so it is skipped here.
        if (type == 0) yield break;
        yield return new ValueUpdate(Value("setpoint", Cch.Key(type)), value,
            HumidityControlSetpointCc.SetpointMetadata(type, Sg2.Scale(Sg2.HumidityScales, scale).Unit));
        yield return new ValueUpdate(Value("setpointScale", Cch.Key(type)), (int)scale, HumidityControlSetpointCc.SetpointScaleMetadata(type));
    }

    /// <summary>
    /// The values with the stored range of the setpoint in its metadata; only the unit follows the reported scale
    /// (zwave-js <c>persistValues</c>).
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        var key = Cch.Key(type);
        foreach (var update in GetValues())
        {
            yield return update.Id.Property switch
            {
                "setpoint" => update with
                {
                    Metadata = HumidityControlSetpointCc.SetpointMetadata(type, update.Metadata?.Unit,
                        Sg2.Number(storedValue(Value("setpointMin", key))), Sg2.Number(storedValue(Value("setpointMax", key)))),
                },
                "setpointScale" => update with
                {
                    Metadata = HumidityControlSetpointCc.SetpointScaleMetadata(type, Sg2.Numbers(storedValue(Value("supportedScales", key)))),
                },
                _ => update,
            };
        }
    }

    internal static HumidityControlSetpointReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        var type = (byte)(p[0] & 0x0F);
        if (type == 0) return new HumidityControlSetpointReport(0, 0, 0);
        var (v, s, _) = CcEncoding.ReadFloatWithScale(p[1..]);
        return new HumidityControlSetpointReport(type, v, s);
    }
}

/// <summary>Asks for the supported setpoint types.</summary>
public sealed class HumidityControlSetpointSupportedGet : CcGet<HumidityControlSetpointSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlSetpoint;

    /// <inheritdoc/>
    public override byte Command => HumidityControlSetpointCc.SupportedGet;
}

/// <summary>The supported setpoint types.</summary>
/// <param name="supportedSetpointTypes">The types.</param>
public sealed class HumidityControlSetpointSupportedReport(IReadOnlyList<int> supportedSetpointTypes) : CommandClass
{
    /// <summary>The types.</summary>
    public IReadOnlyList<int> SupportedSetpointTypes => supportedSetpointTypes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlSetpoint;

    /// <inheritdoc/>
    public override byte Command => HumidityControlSetpointCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Bytes(BitMask.Encode(supportedSetpointTypes, supportedSetpointTypes.Count == 0 ? 0 : supportedSetpointTypes.Max(), 0));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedSetpointTypes"), supportedSetpointTypes);
    }

    internal static HumidityControlSetpointSupportedReport Parse(CcFrame frame, CcContext context)
    {
        if (frame.Payload.Length < 1) throw new PayloadTooShortException(1, 0);
        return new HumidityControlSetpointSupportedReport(BitMask.Parse(frame.Payload.Span, 0));
    }
}

/// <summary>Asks for the scales a setpoint type supports.</summary>
/// <param name="setpointType">The setpoint type.</param>
public sealed class HumidityControlSetpointScaleSupportedGet(byte setpointType) : CcGet<HumidityControlSetpointScaleSupportedReport>
{
    /// <summary>The setpoint type.</summary>
    public byte SetpointType => setpointType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlSetpoint;

    /// <inheritdoc/>
    public override byte Command => HumidityControlSetpointCc.ScaleSupportedGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(setpointType & 0x0F));

    internal static HumidityControlSetpointScaleSupportedGet Parse(CcFrame frame, CcContext context) => new((byte)(frame.Reader().ReadByte() & 0x0F));
}

/// <summary>The supported scales (0 = percent, 1 = g/m³).</summary>
/// <param name="supportedScales">The scales.</param>
public sealed class HumidityControlSetpointScaleSupportedReport(IReadOnlyList<int> supportedScales) : CommandClass
{
    /// <summary>The scales.</summary>
    public IReadOnlyList<int> SupportedScales => supportedScales;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlSetpoint;

    /// <inheritdoc/>
    public override byte Command => HumidityControlSetpointCc.ScaleSupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Bytes(BitMask.Encode(supportedScales, 3, 0));

    internal static HumidityControlSetpointScaleSupportedReport Parse(CcFrame frame, CcContext context) =>
        new(BitMask.Parse([(byte)(frame.Reader().ReadByte() & 0x0F)], 0));
}

/// <summary>Asks for the range of a setpoint.</summary>
/// <param name="setpointType">The setpoint type.</param>
public sealed class HumidityControlSetpointCapabilitiesGet(byte setpointType) : CcGet<HumidityControlSetpointCapabilitiesReport>
{
    /// <summary>The setpoint type.</summary>
    public byte SetpointType => setpointType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlSetpoint;

    /// <inheritdoc/>
    public override byte Command => HumidityControlSetpointCc.CapabilitiesGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(setpointType & 0x0F));

    internal static HumidityControlSetpointCapabilitiesGet Parse(CcFrame frame, CcContext context) => new((byte)(frame.Reader().ReadByte() & 0x0F));
}

/// <summary>The range of a setpoint.</summary>
/// <param name="type">The setpoint type.</param>
/// <param name="minValue">Lowest value.</param>
/// <param name="minValueScale">Scale of the lowest value.</param>
/// <param name="maxValue">Highest value.</param>
/// <param name="maxValueScale">Scale of the highest value.</param>
public sealed class HumidityControlSetpointCapabilitiesReport(byte type, double minValue, byte minValueScale, double maxValue, byte maxValueScale)
    : CommandClass
{
    /// <summary>The setpoint type.</summary>
    public byte Type => type;

    /// <summary>Lowest value.</summary>
    public double MinValue => minValue;

    /// <summary>Scale of the lowest value.</summary>
    public byte MinValueScale => minValueScale;

    /// <summary>Highest value.</summary>
    public double MaxValue => maxValue;

    /// <summary>Scale of the highest value.</summary>
    public byte MaxValueScale => maxValueScale;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlSetpoint;

    /// <inheritdoc/>
    public override byte Command => HumidityControlSetpointCc.CapabilitiesReport;

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (type == 0) yield break;
        yield return new ValueUpdate(Value("setpointMin", Cch.Key(type)), minValue);
        yield return new ValueUpdate(Value("setpointMax", Cch.Key(type)), maxValue);
    }

    /// <summary>The setpoint metadata these capabilities define (zwave-js persistValues).</summary>
    public ValueMetadata SetpointMetadata()
    {
        var unit = HumidityControlSetpointCc.ScaleUnit(minValueScale);
        if (unit.Length == 0) unit = HumidityControlSetpointCc.ScaleUnit(maxValueScale);
        return HumidityControlSetpointCc.SetpointMetadata(type, unit, minValue, maxValue);
    }

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(type & 0x0F)).WriteFloatWithScale(minValue, minValueScale).WriteFloatWithScale(maxValue, maxValueScale);

    internal static HumidityControlSetpointCapabilitiesReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        var (min, minScale, read) = CcEncoding.ReadFloatWithScale(p[1..]);
        var (max, maxScale, _) = CcEncoding.ReadFloatWithScale(p[(1 + read)..]);
        return new HumidityControlSetpointCapabilitiesReport((byte)(p[0] & 0x0F), min, minScale, max, maxScale);
    }
}
