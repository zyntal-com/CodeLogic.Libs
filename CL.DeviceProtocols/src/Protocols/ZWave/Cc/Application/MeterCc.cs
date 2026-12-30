using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/MeterCC.ts (implemented version 6).

/// <summary>Meter CC (0x32): electricity, gas, water, heating and cooling meters.</summary>
public static class MeterCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x01;
    /// <summary>Report.</summary>
    public const byte Report = 0x02;
    /// <summary>Supported Get (version 2).</summary>
    public const byte SupportedGet = 0x03;
    /// <summary>Supported Report (version 2).</summary>
    public const byte SupportedReport = 0x04;
    /// <summary>Reset (version 2).</summary>
    public const byte Reset = 0x05;

    /// <summary>"type" (internal).</summary>
    public static ValueId TypeValue(byte endpoint = 0) => new(CommandClasses.Meter, endpoint, "type");
    /// <summary>"supportsReset" (internal).</summary>
    public static ValueId SupportsReset(byte endpoint = 0) => new(CommandClasses.Meter, endpoint, "supportsReset");
    /// <summary>"supportedScales" (internal).</summary>
    public static ValueId SupportedScales(byte endpoint = 0) => new(CommandClasses.Meter, endpoint, "supportedScales");
    /// <summary>"supportedRateTypes" (internal).</summary>
    public static ValueId SupportedRateTypes(byte endpoint = 0) => new(CommandClasses.Meter, endpoint, "supportedRateTypes");
    /// <summary>"reset" without key: resets all accumulated values.</summary>
    public static ValueId ResetAll(byte endpoint = 0) => new(CommandClasses.Meter, endpoint, "reset");

    /// <summary>"reset" of one accumulated value (version 6).</summary>
    public static ValueId ResetSingle(int meterType, MeterRateType rateType, int scale, byte endpoint = 0) =>
        new(CommandClasses.Meter, endpoint, "reset", Cch.Key(PropertyKey(meterType, rateType, scale)));

    /// <summary>"value" of a meter type, rate type and scale.</summary>
    public static ValueId MeterValue(int meterType, MeterRateType rateType, int scale, byte endpoint = 0) =>
        new(CommandClasses.Meter, endpoint, "value", Cch.Key(PropertyKey(meterType, rateType, scale)));

    /// <summary>The numeric property key of a meter value (zwave-js <c>meterTypesToPropertyKey</c>).</summary>
    public static int PropertyKey(int meterType, MeterRateType rateType, int scale) => (meterType << 16) | (scale << 8) | (int)rateType;

    /// <summary>Splits a numeric property key into meter type, rate type and scale.</summary>
    public static (int MeterType, MeterRateType RateType, int Scale) SplitPropertyKey(int key) =>
        (key >>> 16, (MeterRateType)(key & 0xFF), (key >>> 8) & 0xFF);

    /// <summary>Whether a meter scale is an accumulated value that can be reset (zwave-js <c>isAccumulatedValue</c>).</summary>
    public static bool IsAccumulatedValue(int meterType, int scale) => meterType switch
    {
        0x01 => scale is 0x00 or 0x01 or 0x03 or 0x08,
        0x02 => scale is 0x00 or 0x01 or 0x03,
        0x03 => scale is 0x00 or 0x01 or 0x02 or 0x03,
        0x04 or 0x05 => scale == 0x00,
        _ => false,
    };

    /// <summary>
    /// The stored values that are 0 after the node carried out a reset: the one reading of a "reset" value with a key, or
    /// every accumulated reading of the endpoint for the one without (zwave-js <c>optimisticallyUpdateRelatedValues</c>).
    /// zwave-js applies them when Supervision confirmed the reset, and polls the readings otherwise.
    /// </summary>
    /// <param name="reset">The "reset" value that was set.</param>
    /// <param name="stored">The node's stored values.</param>
    public static IReadOnlyList<ValueUpdate> ValuesAfterReset(ValueId reset, IReadOnlyDictionary<ValueId, object?> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (reset.CommandClass != CommandClasses.Meter || reset.Property != "reset") return [];
        if (reset.PropertyKey is not null)
        {
            if (reset.KeyAsInt() is not { } key) return [];
            var (meterType, _, scale) = SplitPropertyKey(key);
            return IsAccumulatedValue(meterType, scale) ? [new ValueUpdate(reset with { Property = "value" }, 0d)] : [];
        }
        return
        [
            .. stored.Keys
                .Where(id => id.CommandClass == CommandClasses.Meter && id.Endpoint == reset.Endpoint && id.Property == "value"
                    && id.KeyAsInt() is { } k && IsAccumulatedValue(SplitPropertyKey(k).MeterType, SplitPropertyKey(k).Scale))
                .Select(id => new ValueUpdate(id, 0d)),
        ];
    }

    /// <summary>The label of a meter value, e.g. "Electric Consumption [kWh]" (zwave-js <c>getValueLabel</c>).</summary>
    public static string ValueLabel(int meterType, int scale, MeterRateType rateType)
    {
        var scaleLabel = (MeterTypes.GetScale(meterType, scale) ?? MeterScale.Unknown(scale)).Label;
        return MeterTypes.GetName(meterType) + rateType switch
        {
            MeterRateType.Consumed => $" Consumption [{scaleLabel}]",
            MeterRateType.Produced => $" Production [{scaleLabel}]",
            _ => $" [{scaleLabel}]",
        };
    }

    /// <summary>Metadata of "reset" without key.</summary>
    public static ValueMetadata ResetAllMetadata { get; } = ResetMetadata("Reset accumulated values");

    private static ValueMetadata ResetMetadata(string label) => new()
    {
        Kind = ValueKind.Boolean,
        Readable = false,
        Writeable = true,
        Label = label,
        States = new Dictionary<long, string> { [1] = "Reset" },
    };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Meter, 6, new Dictionary<byte, CcParser>
    {
        [Get] = MeterGet.Parse,
        [Report] = MeterReport.Parse,
        [SupportedGet] = (_, _) => new MeterSupportedGet(),
        [SupportedReport] = MeterSupportedReport.Parse,
        [Reset] = MeterReset.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = SetValueFor,
        PollValue = PollValueFor,
    };

    private static CommandClass? SetValueFor(ValueId id, object? value, ValueSetOptions options)
    {
        if (id.Property != "reset") return null;
        if (id.PropertyKey is not null && id.KeyAsInt() is null)
            throw new ArgumentException($"Unsupported property key {id.PropertyKey} for Meter reset.");
        if (value is not true) throw new ArgumentException($"Expected true, got {value ?? "null"}.");
        if (id.KeyAsInt() is { } key)
        {
            var (meterType, rateType, scale) = SplitPropertyKey(key);
            return new MeterReset(new MeterResetTarget((byte)meterType, scale, rateType, 0));
        }
        return new MeterReset();
    }

    private static CommandClass? PollValueFor(ValueId id)
    {
        if (id.Property is not ("value" or "previousValue" or "deltaTime")) return null;
        if (id.PropertyKey is null) throw new ArgumentException($"The property key is missing for Meter {id.Property}.");
        var key = id.KeyAsInt() ?? throw new ArgumentException($"Unsupported property key {id.PropertyKey} for Meter {id.Property}.");
        var (_, rateType, scale) = SplitPropertyKey(key);
        return new MeterGet(scale, rateType);
    }

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            if (ctx.Version >= 2)
            {
                ctx.Log("querying meter support...");
                var supported = await ctx.GetAsync(new MeterSupportedGet(), ct).ConfigureAwait(false);
                if (supported.IsFailure)
                {
                    ctx.Log("Querying meter support timed out, skipping interview...");
                    return supported.Ok();
                }
                var s = supported.Value!;
                ctx.Log($"received meter support: type {MeterTypes.GetName(s.MeterType)}, scales "
                    + string.Join(", ", s.SupportedScales.Select(x => (MeterTypes.GetScale(s.MeterType, x) ?? MeterScale.Unknown(x)).Label))
                    + $", rate types {string.Join(", ", s.SupportedRateTypes)}, supports reset: {s.SupportsReset}");
                // zwave-js creates the reset metadata when it stores the Supported Report.
                if (s.SupportsReset)
                {
                    if (ctx.Version < 6)
                    {
                        ctx.SetMetadata(ResetAll(ctx.EndpointIndex), ResetAllMetadata);
                    }
                    else
                    {
                        foreach (var scale in s.SupportedScales)
                        {
                            if (!IsAccumulatedValue(s.MeterType, scale)) continue;
                            foreach (var rateType in s.SupportedRateTypes)
                                ctx.SetMetadata(ResetSingle(s.MeterType, rateType, scale, ctx.EndpointIndex),
                                    ResetMetadata($"Reset {ValueLabel(s.MeterType, scale, rateType)}"));
                        }
                    }
                }
            }
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            if (ctx.Version == 1)
            {
                ctx.Log("querying default meter value...");
                await ctx.GetAsync(new MeterGet(), ct).ConfigureAwait(false);
                return Result.Success();
            }
            var type = ctx.GetValue(TypeValue(ctx.EndpointIndex)) is { } t ? Cch.ToInt(t) : 0;
            var scales = Group1Helpers.IntList(ctx.GetValue(SupportedScales(ctx.EndpointIndex))) ?? [];
            var rateTypes = Group1Helpers.IntList(ctx.GetValue(SupportedRateTypes(ctx.EndpointIndex))) ?? [];
            IReadOnlyList<MeterRateType?> rates = rateTypes.Count > 0 ? [.. rateTypes.Select(r => (MeterRateType?)r)] : [null];
            foreach (var rateType in rates)
            {
                foreach (var scale in scales)
                {
                    ctx.Log($"querying meter value (type = {MeterTypes.GetName(type)}, scale = "
                        + $"{(MeterTypes.GetScale(type, scale) ?? MeterScale.Unknown(scale)).Label}"
                        + (rateType is { } rt ? $", rate type = {rt}" : "") + ")...");
                    await ctx.GetAsync(new MeterGet(scale, rateType), ct).ConfigureAwait(false);
                }
            }
            return Result.Success();
        }
    }

    // Float encoding with a shared size/precision (zwave-js encodeFloatWithScale overrides and getSharedFloatParameters).

    internal static int? MinIntegerSize(double value) => value switch
    {
        >= sbyte.MinValue and <= sbyte.MaxValue => 1,
        >= short.MinValue and <= short.MaxValue => 2,
        >= int.MinValue and <= int.MaxValue => 4,
        _ => null,
    };

    internal static (int Precision, int Size) FloatParameters(double value)
    {
        var precision = CcEncoding.GetPrecision(value);
        var size = MinIntegerSize(Math.Round(value * Math.Pow(10, precision)))
            ?? throw new ArgumentException($"Cannot encode the value {value} because it is too large or too small to fit into 4 bytes.");
        return (precision, size);
    }

    internal static (int Precision, int Size) SharedFloatParameters(double value, double previousValue)
    {
        var valuePrecision = CcEncoding.GetPrecision(value);
        var maxPrecision = Math.Max(valuePrecision, CcEncoding.GetPrecision(previousValue));
        for (var precision = maxPrecision; precision >= valuePrecision; precision--)
        {
            var valueSize = MinIntegerSize(Math.Round(value * Math.Pow(10, precision)));
            var previousSize = MinIntegerSize(Math.Round(previousValue * Math.Pow(10, precision)));
            if (valueSize is { } a && previousSize is { } b) return (precision, Math.Max(a, b));
        }
        throw new ArgumentException($"Cannot encode the previous value {previousValue} with the precision of the current value {value}.");
    }

    internal static void WriteFloat(PayloadWriter writer, double value, int scale, (int Precision, int Size) parameters, bool header = true)
    {
        var raw = (long)Math.Round(value * Math.Pow(10, parameters.Precision));
        var size = Math.Max(parameters.Size, MinIntegerSize(raw) ?? throw new ArgumentException($"Cannot encode the value {value}."));
        if (header) writer.Byte((byte)(((parameters.Precision & 0b111) << 5) | ((scale & 0b11) << 3) | (size & 0b111)));
        writer.WriteSigned(raw, size);
    }

    /// <summary>Writes the type byte and value (zwave-js <c>encodeMeterValueAndInfo</c>); returns the scale2 byte if needed.</summary>
    internal static byte? WriteValueAndInfo(PayloadWriter writer, int meterType, MeterRateType rateType, int scale, double value,
        (int Precision, int Size) parameters)
    {
        var scale1 = scale >= 7 ? 7 : scale & 0b111;
        byte? scale2 = scale >= 7 ? (byte)(scale - 7) : null;
        writer.Byte((byte)((meterType & 0b0001_1111) | (((int)rateType & 0b11) << 5) | ((scale1 >> 2) << 7)));
        WriteFloat(writer, value, scale1 & 0b11, parameters);
        return scale2;
    }

    /// <summary>Reads the type byte and value (zwave-js <c>parseMeterValueAndInfo</c>).</summary>
    internal static (byte Type, MeterRateType RateType, int Scale1, double Value, int BytesRead) ReadValueAndInfo(ReadOnlySpan<byte> data)
    {
        if (data.Length < 1) throw new PayloadTooShortException(1, 0);
        var type = (byte)(data[0] & 0b0001_1111);
        var rateType = (MeterRateType)((data[0] & 0b0110_0000) >> 5);
        var scale1Bit2 = (data[0] & 0b1000_0000) >> 7;
        var (value, scaleBits10, bytesRead) = CcEncoding.ReadFloatWithScale(data[1..]);
        return (type, rateType, (scale1Bit2 << 2) | scaleBits10, value, bytesRead + 1);
    }

    /// <summary>zwave-js <c>parseScale</c>: scale 7 is followed by a scale2 byte.</summary>
    internal static int ReadScale(int scale1, ReadOnlySpan<byte> data, int scale2Offset)
    {
        if (scale1 != 7) return scale1;
        if (data.Length < scale2Offset + 1) throw new PayloadTooShortException(scale2Offset + 1, data.Length);
        return scale1 + data[scale2Offset];
    }
}

/// <summary>The rate type of a meter value.</summary>
public enum MeterRateType : byte
{
    /// <summary>Unspecified.</summary>
    Unspecified = 0x00,
    /// <summary>Consumed (import).</summary>
    Consumed = 0x01,
    /// <summary>Produced (export).</summary>
    Produced = 0x02,
}

/// <summary>Asks for a meter value.</summary>
/// <param name="scale">The scale (version 2; scales above 7 from version 4).</param>
/// <param name="rateType">The rate type (version 4).</param>
public sealed class MeterGet(int? scale = null, MeterRateType? rateType = null) : CcGet<MeterReport>
{
    /// <summary>The scale.</summary>
    public int? Scale => scale;

    /// <summary>The rate type.</summary>
    public MeterRateType? RateType => rateType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Meter;

    /// <inheritdoc/>
    public override byte Command => MeterCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var version = context.VersionFor(this);
        int scale1;
        var scale2 = 0;
        var length = 0;
        if (scale is not { } s) scale1 = 0;
        else if (version >= 4 && s >= 7)
        {
            scale1 = 7;
            scale2 = s >>> 3;
            length = 2;
        }
        else if (version >= 3)
        {
            scale1 = s & 0b111;
            length = 1;
        }
        else if (version >= 2)
        {
            scale1 = s & 0b11;
            length = 1;
        }
        else scale1 = 0;
        var rateTypeFlags = 0;
        if (version >= 4 && rateType is { } rt)
        {
            rateTypeFlags = (int)rt & 0b11;
            length = Math.Max(length, 1);
        }
        if (length >= 1) writer.Byte((byte)((rateTypeFlags << 6) | (scale1 << 3)));
        if (length >= 2) writer.Byte((byte)scale2);
    }

    /// <inheritdoc/>
    protected override bool Matches(MeterReport report) =>
        (scale is null || scale == report.Scale) && (rateType is null || rateType == report.RateType);

    internal static MeterGet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) return new MeterGet();
        var rateType = (MeterRateType)((p[0] & 0b1100_0000) >> 6);
        var scale = (p[0] & 0b0011_1000) >> 3;
        if (scale == 7)
        {
            if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
            scale += p[1];
        }
        return new MeterGet(scale, rateType);
    }
}

/// <summary>A meter value.</summary>
/// <param name="meterType">The meter type.</param>
/// <param name="scale">The scale.</param>
/// <param name="value">The value.</param>
/// <param name="rateType">The rate type (version 2).</param>
/// <param name="deltaTime">Seconds since the previous value (version 2); null: unknown.</param>
/// <param name="previousValue">The previous value (version 2).</param>
public sealed class MeterReport(byte meterType, int scale, double value, MeterRateType rateType = MeterRateType.Unspecified,
    ushort? deltaTime = null, double? previousValue = null) : CommandClass
{
    private byte _version = 6;

    /// <summary>The meter type.</summary>
    public byte MeterType => meterType;

    /// <summary>The scale.</summary>
    public int Scale => scale;

    /// <summary>The value.</summary>
    public double Reading => value;

    /// <summary>The rate type.</summary>
    public MeterRateType RateType => rateType;

    /// <summary>Seconds since the previous value; null: unknown.</summary>
    public ushort? DeltaTime => deltaTime;

    /// <summary>The previous value.</summary>
    public double? PreviousValue => previousValue;

    /// <summary>The rate type the value is stored under (Unspecified before version 2).</summary>
    public MeterRateType ValueRateType => _version >= 2 ? rateType : MeterRateType.Unspecified;

    /// <summary>The scale the value is stored under (only the lower 2 bits before version 3).</summary>
    public int ValueScale => _version >= 3 ? scale : scale & 0b11;

    /// <summary>Whether the meter type and scale are known (zwave-js measurement validation).</summary>
    public bool IsKnownMeasurement => MeterTypes.Get(meterType) is not null && MeterTypes.GetScale(meterType, ValueScale) is not null;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Meter;

    /// <inheritdoc/>
    public override byte Command => MeterCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var includePrevious = deltaTime != 0 && previousValue is not null;
        var parameters = includePrevious ? MeterCc.SharedFloatParameters(value, previousValue!.Value) : MeterCc.FloatParameters(value);
        var scale2 = MeterCc.WriteValueAndInfo(writer, meterType, rateType, scale, value, parameters);
        writer.UInt16(deltaTime ?? 0xFFFF);
        if (includePrevious) MeterCc.WriteFloat(writer, previousValue!.Value, 0, parameters, header: false);
        if (scale2 is { } s2) writer.Byte(s2);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() => GetValues(_ => null);

    /// <summary>
    /// The values, with access to stored values for zwave-js' version 2 validation (meter type, scale and rate type
    /// must match the stored Supported Report, when known). A value that fails validation reports nothing.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        if (!IsKnownMeasurement) yield break;
        var rate = ValueRateType;
        var scaleNumber = ValueScale;
        if (_version >= 2)
        {
            if (storedValue(MeterCc.TypeValue(EndpointIndex)) is { } expected && Cch.ToInt(expected) != meterType) yield break;
            if (Group1Helpers.IntList(storedValue(MeterCc.SupportedScales(EndpointIndex))) is { Count: > 0 } scales
                && !scales.Contains(scaleNumber)) yield break;
            if (Group1Helpers.IntList(storedValue(MeterCc.SupportedRateTypes(EndpointIndex))) is { Count: > 0 } rates
                && !rates.Contains((int)rate)) yield break;
        }
        var unit = MeterTypes.GetScale(meterType, scaleNumber)?.Unit;
        yield return new ValueUpdate(MeterCc.MeterValue(meterType, rate, scaleNumber, EndpointIndex), value,
            ValueMetadata.ReadOnlyNumber(MeterCc.ValueLabel(meterType, scaleNumber, rate), unit: unit));
    }

    internal static MeterReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        var (type, rateType, scale1, value, bytesRead) = MeterCc.ReadValueAndInfo(p);
        var offset = bytesRead;
        var floatSize = bytesRead - 2;
        ushort? deltaTime;
        double? previousValue = null;
        if (p.Length >= offset + 2)
        {
            var dt = (ushort)((p[offset] << 8) | p[offset + 1]);
            offset += 2;
            deltaTime = dt == 0xFFFF ? null : dt;
            if (dt != 0 && p.Length >= offset + floatSize)
            {
                byte[] prev = [p[1], .. p[offset..]];
                previousValue = CcEncoding.ReadFloatWithScale(prev).Value;
                offset += floatSize;
            }
        }
        else
        {
            deltaTime = 0;
        }
        var scale = MeterCc.ReadScale(scale1, p, offset);
        return new MeterReport(type, scale, value, rateType, deltaTime, previousValue)
        {
            _version = Group1Helpers.EffectiveVersion(context, frame, 6),
        };
    }
}

/// <summary>Asks for the meter type and supported scales (version 2).</summary>
public sealed class MeterSupportedGet : CcGet<MeterSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Meter;

    /// <inheritdoc/>
    public override byte Command => MeterCc.SupportedGet;
}

/// <summary>The meter type and supported scales (version 2).</summary>
/// <param name="meterType">The meter type.</param>
/// <param name="supportsReset">Whether Reset is supported.</param>
/// <param name="supportedScales">The scales.</param>
/// <param name="supportedRateTypes">The rate types (version 4).</param>
public sealed class MeterSupportedReport(byte meterType, bool supportsReset, IReadOnlyList<int> supportedScales,
    IReadOnlyList<MeterRateType> supportedRateTypes) : CommandClass
{
    /// <summary>The meter type.</summary>
    public byte MeterType => meterType;

    /// <summary>Whether Reset is supported.</summary>
    public bool SupportsReset => supportsReset;

    /// <summary>The scales.</summary>
    public IReadOnlyList<int> SupportedScales => supportedScales;

    /// <summary>The rate types.</summary>
    public IReadOnlyList<MeterRateType> SupportedRateTypes => supportedRateTypes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Meter;

    /// <inheritdoc/>
    public override byte Command => MeterCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var typeByte = (meterType & 0b0001_1111)
            | (supportedRateTypes.Contains(MeterRateType.Consumed) ? 0b0010_0000 : 0)
            | (supportedRateTypes.Contains(MeterRateType.Produced) ? 0b0100_0000 : 0)
            | (supportsReset ? 0b1000_0000 : 0);
        var mask = BitMask.Encode(supportedScales, supportedScales.Count == 0 ? 0 : supportedScales.Max(), -1);
        writer.Byte((byte)typeByte).Byte((byte)((mask[0] >> 1) | (mask.Length > 1 ? 0b1000_0000 : 0)));
        if (mask.Length > 1) writer.Byte((byte)(mask.Length - 1)).Bytes(mask.AsSpan(1));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("type"), (int)meterType);
        yield return new ValueUpdate(Value("supportsReset"), supportsReset);
        yield return new ValueUpdate(Value("supportedScales"), supportedScales);
        yield return new ValueUpdate(Value("supportedRateTypes"), (IReadOnlyList<int>)[.. supportedRateTypes.Select(r => (int)r)]);
    }

    internal static MeterSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var type = (byte)(p[0] & 0b0001_1111);
        var supportsReset = (p[0] & 0b1000_0000) != 0;
        List<int> scales;
        if ((p[1] & 0b1000_0000) != 0)
        {
            if (p.Length < 3) throw new PayloadTooShortException(3, p.Length);
            var extra = p[2];
            if (p.Length < 3 + extra) throw new PayloadTooShortException(3 + extra, p.Length);
            byte[] mask = [(byte)(p[1] & 0b0111_1111), .. p.Slice(3, extra)];
            scales = [.. BitMask.Parse(mask, 0).Select(s => s >= 8 ? s - 1 : s)];
        }
        else
        {
            scales = BitMask.Parse(p.Slice(1, 1), 0);
        }
        var rateTypes = BitMask.Parse([(byte)((p[0] & 0b0110_0000) >> 5)], 1).Select(r => (MeterRateType)r).ToList();
        return new MeterSupportedReport(type, supportsReset, scales, rateTypes);
    }
}

/// <summary>What a version 6 Reset resets, and to which value.</summary>
/// <param name="MeterType">The meter type.</param>
/// <param name="Scale">The scale.</param>
/// <param name="RateType">The rate type.</param>
/// <param name="TargetValue">The value to reset to.</param>
public sealed record MeterResetTarget(byte MeterType, int Scale, MeterRateType RateType, double TargetValue);

/// <summary>Resets all accumulated values, or (version 6) one value to a target.</summary>
/// <param name="target">The value to reset (version 6); null resets all.</param>
public sealed class MeterReset(MeterResetTarget? target = null) : CommandClass
{
    /// <summary>The value to reset, or null for all.</summary>
    public MeterResetTarget? Target => target;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Meter;

    /// <inheritdoc/>
    public override byte Command => MeterCc.Reset;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        if (target is null) return;
        var scale2 = MeterCc.WriteValueAndInfo(writer, target.MeterType, target.RateType, target.Scale, target.TargetValue,
            MeterCc.FloatParameters(target.TargetValue));
        if (scale2 is { } s2) writer.Byte(s2);
    }

    internal static MeterReset Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length == 0) return new MeterReset();
        var (type, rateType, scale1, value, bytesRead) = MeterCc.ReadValueAndInfo(p);
        return new MeterReset(new MeterResetTarget(type, MeterCc.ReadScale(scale1, p, bytesRead), rateType, value));
    }
}
