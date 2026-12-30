using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/ThermostatSetpointCC.ts (implemented version 3).

/// <summary>Thermostat Setpoint CC (0x43): target temperatures per setpoint type.</summary>
public static class ThermostatSetpointCc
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
    /// <summary>Capabilities Get (version 3).</summary>
    public const byte CapabilitiesGet = 0x09;
    /// <summary>Capabilities Report (version 3).</summary>
    public const byte CapabilitiesReport = 0x0A;

    /// <summary>Setpoint type names as zwave-js <c>ThermostatSetpointType</c>.</summary>
    public static IReadOnlyDictionary<int, string> TypeNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "N/A",
        [0x01] = "Heating",
        [0x02] = "Cooling",
        [0x07] = "Furnace",
        [0x08] = "Dry Air",
        [0x09] = "Moist Air",
        [0x0A] = "Auto Changeover",
        [0x0B] = "Energy Save Heating",
        [0x0C] = "Energy Save Cooling",
        [0x0D] = "Away Heating",
        [0x0E] = "Away Cooling",
        [0x0F] = "Full Power",
    };

    /// <summary>Maps the bits of the supported-types bitmask (interpretation A) to setpoint types.</summary>
    internal static readonly byte[] TypeMap = [0x00, 0x01, 0x02, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F];

    /// <summary>"supportedSetpointTypes" (internal).</summary>
    public static ValueId SupportedSetpointTypes(byte endpoint = 0) => new(CommandClasses.ThermostatSetpoint, endpoint, "supportedSetpointTypes");
    /// <summary>"setpoint" for a setpoint type.</summary>
    public static ValueId Setpoint(int setpointType, byte endpoint = 0) => new(CommandClasses.ThermostatSetpoint, endpoint, "setpoint", Cch.Key(setpointType));
    /// <summary>"setpointScale" for a setpoint type (internal): the scale the device reported, used when setting.</summary>
    public static ValueId SetpointScale(int setpointType, byte endpoint = 0) => new(CommandClasses.ThermostatSetpoint, endpoint, "setpointScale", Cch.Key(setpointType));

    /// <summary>"setpointMin" for a setpoint type (internal): the lowest value of the capabilities.</summary>
    /// <remarks>
    /// zwave-js keeps the range only in the metadata of "setpoint". Storing it lets every report rebuild that metadata,
    /// also after a restart from the network cache.
    /// </remarks>
    public static ValueId SetpointMin(int setpointType, byte endpoint = 0) => new(CommandClasses.ThermostatSetpoint, endpoint, "setpointMin", Cch.Key(setpointType));
    /// <summary>"setpointMax" for a setpoint type (internal): the highest value of the capabilities.</summary>
    public static ValueId SetpointMax(int setpointType, byte endpoint = 0) => new(CommandClasses.ThermostatSetpoint, endpoint, "setpointMax", Cch.Key(setpointType));

    /// <summary>Metadata of a setpoint value.</summary>
    public static ValueMetadata SetpointMetadata(int setpointType, string? unit = null, double? min = null, double? max = null) =>
        ValueMetadata.Number($"Setpoint ({Sg2.Name(TypeNames, setpointType)})", min, max, unit);

    /// <summary>The unit of a temperature scale ("" when unknown).</summary>
    public static string ScaleUnit(int scale) => Sg2.Scale(Sg2.TemperatureScales, scale).Unit ?? "";

    /// <summary>The definition.</summary>
    /// <remarks>
    /// <see cref="CcDefinition.SetValue"/> accepts a number, sent in the scale the device last reported for the setpoint
    /// ("setpointScale"; Celsius when none is known), or a <see cref="ThermostatSetpointValue"/> with its own scale.
    /// </remarks>
    public static CcDefinition Definition { get; } = new(CommandClasses.ThermostatSetpoint, 3, new Dictionary<byte, CcParser>
    {
        [Set] = ThermostatSetpointSet.Parse,
        [Get] = ThermostatSetpointGet.Parse,
        [Report] = ThermostatSetpointReport.Parse,
        [SupportedGet] = (_, _) => new ThermostatSetpointSupportedGet(),
        [SupportedReport] = ThermostatSetpointSupportedReport.Parse,
        [CapabilitiesGet] = ThermostatSetpointCapabilitiesGet.Parse,
        [CapabilitiesReport] = ThermostatSetpointCapabilitiesReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, options) =>
        {
            if (id.Property != "setpoint") return null;
            var type = id.KeyAsInt() ?? throw new ArgumentException("\"setpoint\" must be further specified by a numeric property key");
            return value is ThermostatSetpointValue v
                ? new ThermostatSetpointSet((byte)type, v.Value, v.Scale)
                : new ThermostatSetpointSet((byte)type, Cch.ToNumber(value),
                    (byte)(Sg2.Number(Sg2.Stored(options, SetpointScale(type, id.Endpoint))) ?? 0));
        },
        PollValue = id =>
        {
            if (id.Property != "setpoint") return null;
            var type = id.KeyAsInt() ?? throw new ArgumentException("\"setpoint\" must be further specified by a numeric property key");
            return new ThermostatSetpointGet((byte)type);
        },
    };

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            // A device handler may preset the supported types for devices that cannot report them correctly
            // (zwave-js compat "overrideQueries").
            if (ctx.Device?.IsPreset(SupportedSetpointTypes(ctx.EndpointIndex)) == true)
            {
                ctx.Log("supported setpoint types preset by the device handler");
                return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
            }
            if (ctx.Version <= 2)
            {
                // Versions 1 and 2 use two non-interoperable interpretations of the supported-types bitmask. The spec
                // requires the Supported Get anyway, then each type is probed with a Get: a report of the same type
                // means supported.
                await ctx.GetAsync(new ThermostatSetpointSupportedGet(), ct).ConfigureAwait(false);
                List<int> supported = [];
                for (var type = 0x01; type <= 0x0F; type++)
                {
                    var name = Sg2.Name(TypeNames, type);
                    ctx.Log($"querying current value of setpoint {name}...");
                    var setpoint = await ctx.GetAsync(new ThermostatSetpointGet((byte)type), ct).ConfigureAwait(false);
                    if (setpoint.IsSuccess && setpoint.Value!.Type != 0)
                    {
                        supported.Add(type);
                        ctx.Log($"received current value of setpoint {name}: {setpoint.Value.SetpointValue} {ScaleUnit(setpoint.Value.Scale)}");
                    }
                    else
                    {
                        ctx.Log($"setpoint {name} is not supported");
                    }
                }
                ctx.SetValue(SupportedSetpointTypes(ctx.EndpointIndex), Sg2.List(supported));
                return Result.Success();
            }

            // Version 3 uses interpretation A, so the Supported Report can be relied on.
            ctx.Log("retrieving supported setpoint types...");
            var resp = await ctx.GetAsync(new ThermostatSetpointSupportedGet(), ct).ConfigureAwait(false);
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
                var caps = await ctx.GetAsync(new ThermostatSetpointCapabilitiesGet((byte)type), ct).ConfigureAwait(false);
                if (caps.IsFailure) continue;
                var c = caps.Value!;
                ctx.Log($"received capabilities for setpoint {name}: minimum value: {c.MinValue} {ScaleUnit(c.MinValueScale)}, maximum value: {c.MaxValue} {ScaleUnit(c.MaxValueScale)}");
                // ThermostatSetpointCCCapabilitiesReport.persistValues: predefine the metadata.
                ctx.SetMetadata(Setpoint(c.Type, ctx.EndpointIndex), c.SetpointMetadata());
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
                var setpoint = await ctx.GetAsync(new ThermostatSetpointGet((byte)type), ct).ConfigureAwait(false);
                if (setpoint.IsSuccess && setpoint.Value!.Type != 0)
                    ctx.Log($"received current value of setpoint {name}: {setpoint.Value.SetpointValue} {ScaleUnit(setpoint.Value.Scale)}");
            }
            return Result.Success();
        }
    }
}

/// <summary>A setpoint value with the scale to send it in (0 = Celsius, 1 = Fahrenheit), for <see cref="CcDefinition.SetValue"/>.</summary>
/// <param name="Value">The value.</param>
/// <param name="Scale">The scale.</param>
public readonly record struct ThermostatSetpointValue(double Value, byte Scale);

/// <summary>Sets a setpoint.</summary>
/// <param name="setpointType">The setpoint type (see <see cref="ThermostatSetpointCc.TypeNames"/>).</param>
/// <param name="value">The value.</param>
/// <param name="scale">The scale (0 = Celsius, 1 = Fahrenheit).</param>
/// <param name="precision">
/// Decimal places to encode with (null: as few as the value needs). Some devices only accept one encoding; a
/// device handler sets it in <c>OnSendingCommand</c> (zwave-js <c>overrideFloatEncoding</c>).
/// </param>
public sealed class ThermostatSetpointSet(byte setpointType, double value, byte scale, int? precision = null) : CommandClass, IFloatEncoded
{
    /// <summary>Decimal places to encode with (null: minimal).</summary>
    public int? Precision { get; set; } = precision;

    /// <summary>Least number of value bytes (1, 2 or 4), or null for the smallest that fits.</summary>
    public int? Size { get; set; }

    /// <summary>The setpoint type.</summary>
    public byte SetpointType => setpointType;

    /// <summary>The value.</summary>
    public double SetpointValue => value;

    /// <summary>The scale.</summary>
    public byte Scale => scale;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatSetpoint;

    /// <inheritdoc/>
    public override byte Command => ThermostatSetpointCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(setpointType & 0x0F)).WriteFloatWithScale(value, scale, Precision, Size);

    internal static ThermostatSetpointSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        var (v, s, _) = CcEncoding.ReadFloatWithScale(p[1..]);
        return new ThermostatSetpointSet((byte)(p[0] & 0x0F), v, s);
    }
}

/// <summary>Asks for a setpoint.</summary>
/// <param name="setpointType">The setpoint type.</param>
public sealed class ThermostatSetpointGet(byte setpointType) : CcGet<ThermostatSetpointReport>
{
    /// <summary>The setpoint type.</summary>
    public byte SetpointType => setpointType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatSetpoint;

    /// <inheritdoc/>
    public override byte Command => ThermostatSetpointCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(setpointType & 0x0F));

    /// <inheritdoc/>
    protected override bool Matches(ThermostatSetpointReport report) => report.Type == setpointType;

    internal static ThermostatSetpointGet Parse(CcFrame frame, CcContext context) => new((byte)(frame.Reader().ReadByte() & 0x0F));
}

/// <summary>A setpoint. Type 0 (N/A) means the requested type is not supported.</summary>
/// <param name="type">The setpoint type.</param>
/// <param name="value">The value.</param>
/// <param name="scale">The scale (0 = Celsius, 1 = Fahrenheit).</param>
public sealed class ThermostatSetpointReport(byte type, double value, byte scale) : CommandClass
{
    /// <summary>The setpoint type.</summary>
    public byte Type => type;

    /// <summary>The value.</summary>
    public double SetpointValue => value;

    /// <summary>The scale.</summary>
    public byte Scale => scale;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatSetpoint;

    /// <inheritdoc/>
    public override byte Command => ThermostatSetpointCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)(type & 0x0F)).WriteFloatWithScale(value, scale);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        // zwave-js stores even type N/A; a value for "setpoint 0" has no meaning, so it is skipped here.
        if (type == 0) yield break;
        yield return new ValueUpdate(Value("setpoint", Cch.Key(type)), value,
            ThermostatSetpointCc.SetpointMetadata(type, Sg2.Scale(Sg2.TemperatureScales, scale).Unit));
        yield return new ValueUpdate(Value("setpointScale", Cch.Key(type)), (int)scale);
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
                    Metadata = ThermostatSetpointCc.SetpointMetadata(type, update.Metadata?.Unit,
                        Sg2.Number(storedValue(Value("setpointMin", key))), Sg2.Number(storedValue(Value("setpointMax", key)))),
                },
                _ => update,
            };
        }
    }

    internal static ThermostatSetpointReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        var type = (byte)(p[0] & 0x0F);
        if (type == 0) return new ThermostatSetpointReport(0, 0, 0);
        var (v, s, _) = CcEncoding.ReadFloatWithScale(p[1..]);
        return new ThermostatSetpointReport(type, v, s);
    }
}

/// <summary>Asks for the supported setpoint types (unreliable before version 3).</summary>
public sealed class ThermostatSetpointSupportedGet : CcGet<ThermostatSetpointSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatSetpoint;

    /// <inheritdoc/>
    public override byte Command => ThermostatSetpointCc.SupportedGet;
}

/// <summary>The supported setpoint types (bitmask interpretation A).</summary>
public sealed class ThermostatSetpointSupportedReport : CommandClass
{
    /// <summary>Creates the report.</summary>
    /// <param name="supportedSetpointTypes">At least one setpoint type.</param>
    public ThermostatSetpointSupportedReport(IReadOnlyList<int> supportedSetpointTypes)
    {
        if (supportedSetpointTypes.Count == 0) throw new ArgumentException("At least one setpoint type must be supported");
        SupportedSetpointTypes = supportedSetpointTypes;
    }

    /// <summary>The setpoint types.</summary>
    public IReadOnlyList<int> SupportedSetpointTypes { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatSetpoint;

    /// <inheritdoc/>
    public override byte Command => ThermostatSetpointCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var bits = SupportedSetpointTypes.Select(t => Array.IndexOf(ThermostatSetpointCc.TypeMap, (byte)t)).Where(i => i >= 0).ToList();
        writer.Bytes(BitMask.Encode(bits, bits.Count == 0 ? 0 : bits.Max(), 0));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedSetpointTypes"), SupportedSetpointTypes);
    }

    internal static ThermostatSetpointSupportedReport Parse(CcFrame frame, CcContext context)
    {
        if (frame.Payload.Length < 1) throw new PayloadTooShortException(1, 0);
        var types = BitMask.Parse(frame.Payload.Span, 0)
            .Where(i => i < ThermostatSetpointCc.TypeMap.Length) // reserved bits have no mapping
            .Select(i => (int)ThermostatSetpointCc.TypeMap[i])
            .ToList();
        if (types.Count == 0) throw new ArgumentException("No supported setpoint type.");
        return new ThermostatSetpointSupportedReport(types);
    }
}

/// <summary>Asks for the range of a setpoint (version 3).</summary>
/// <param name="setpointType">The setpoint type.</param>
public sealed class ThermostatSetpointCapabilitiesGet(byte setpointType) : CcGet<ThermostatSetpointCapabilitiesReport>
{
    /// <summary>The setpoint type.</summary>
    public byte SetpointType => setpointType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatSetpoint;

    /// <inheritdoc/>
    public override byte Command => ThermostatSetpointCc.CapabilitiesGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(setpointType & 0x0F));

    internal static ThermostatSetpointCapabilitiesGet Parse(CcFrame frame, CcContext context) => new((byte)(frame.Reader().ReadByte() & 0x0F));
}

/// <summary>The range of a setpoint (version 3).</summary>
/// <param name="type">The setpoint type.</param>
/// <param name="minValue">Lowest value.</param>
/// <param name="minValueScale">Scale of the lowest value.</param>
/// <param name="maxValue">Highest value.</param>
/// <param name="maxValueScale">Scale of the highest value.</param>
public sealed class ThermostatSetpointCapabilitiesReport(byte type, double minValue, byte minValueScale, double maxValue, byte maxValueScale)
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
    public override CommandClasses Cc => CommandClasses.ThermostatSetpoint;

    /// <inheritdoc/>
    public override byte Command => ThermostatSetpointCc.CapabilitiesReport;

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
        var unit = ThermostatSetpointCc.ScaleUnit(minValueScale);
        if (unit.Length == 0) unit = ThermostatSetpointCc.ScaleUnit(maxValueScale);
        return ThermostatSetpointCc.SetpointMetadata(type, unit, minValue, maxValue);
    }

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(type).WriteFloatWithScale(minValue, minValueScale).WriteFloatWithScale(maxValue, maxValueScale);

    internal static ThermostatSetpointCapabilitiesReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        var (min, minScale, read) = CcEncoding.ReadFloatWithScale(p[1..]);
        var (max, maxScale, _) = CcEncoding.ReadFloatWithScale(p[(1 + read)..]);
        return new ThermostatSetpointCapabilitiesReport(p[0], min, minScale, max, maxScale);
    }
}
