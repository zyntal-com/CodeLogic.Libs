using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/ConfigurationCC.ts (implemented version 4).
//
// Not ported: everything that needs a device config file (paramInformation, partial parameters defined there,
// recommended values, hidden parameters, the V1/V2 query of documented parameters) and the compat flags
// skipConfigurationNameQuery / skipConfigurationInfoQuery.
//
// Differences forced by the framework:
// - zwave-js stores valueSize, valueFormat, isAdvanced, noBulkSupport and requiresReInclusion in the
//   parameter metadata. ValueMetadata has no room for them, so the interview keeps them in the internal value
//   ConfigurationCc.ParameterInfoValue (a dictionary of ConfigurationParameterInfo by parameter number).
// - ConfigurationReport / ConfigurationBulkReport.GetValues() report the value as a signed integer (as the spec
//   says). GetValues(storedValue) and the interview/refresh re-interpret the values of discovered unsigned,
//   enumerated and bit field parameters and split bit fields into their single-bit partial values (property =
//   parameter, propertyKey = bit mask), like zwave-js persistValues does.
// - Multi-segment reports (Name, Info, Bulk with reportsToFollow > 0): the driver hands GetAsync only the
//   first segment. Bulk segments carry their own parameter values and are stored as they arrive; Name/Info
//   segments can be combined with ConfigurationNameReport.Merge / ConfigurationInfoReport.Merge.
// - Before version 3 a report is the only source of a parameter's value size. It is kept in ParameterInfoValue as
//   well, so SetValue sends that size; for a parameter never read, SetValue picks the smallest size that fits.

/// <summary>How a configuration value is encoded (zwave-js <c>ConfigValueFormat</c>).</summary>
public enum ConfigValueFormat : byte
{
    /// <summary>Signed integer (the default).</summary>
    SignedInteger = 0x00,
    /// <summary>Unsigned integer.</summary>
    UnsignedInteger = 0x01,
    /// <summary>Unsigned, one of a set of values (radio buttons).</summary>
    Enumerated = 0x02,
    /// <summary>Unsigned, each bit is a flag (check boxes).</summary>
    BitField = 0x03,
}

/// <summary>What the interview learned about one parameter beyond <see cref="ValueMetadata"/>.</summary>
/// <param name="Parameter">The parameter number.</param>
/// <param name="ValueSize">Value size in bytes (1, 2 or 4; a few devices use 3).</param>
/// <param name="Format">Value format.</param>
/// <param name="IsAdvanced">Advanced parameter (V4).</param>
/// <param name="NoBulkSupport">Cannot be used with Bulk Set/Get (V4).</param>
/// <param name="RequiresReInclusion">Changing it alters the node's capabilities (V4).</param>
/// <param name="BitMasks">For bit fields: the single-bit partial parameters (masks), else empty.</param>
public sealed record ConfigurationParameterInfo(int Parameter, int ValueSize, ConfigValueFormat Format, bool? IsAdvanced,
    bool? NoBulkSupport, bool? RequiresReInclusion, IReadOnlyList<long> BitMasks)
{
    /// <summary>Those of the <see cref="BitMasks"/> whose value has a sign: -1 is all bits set.</summary>
    public IReadOnlyList<long> SignedBitMasks { get; init; } = [];
}

/// <summary>Configuration CC (0x70): device-specific parameters.</summary>
public static class ConfigurationCc
{
    /// <summary>Default Reset (V4).</summary>
    public const byte DefaultReset = 0x01;
    /// <summary>Set.</summary>
    public const byte Set = 0x04;
    /// <summary>Get.</summary>
    public const byte Get = 0x05;
    /// <summary>Report.</summary>
    public const byte Report = 0x06;
    /// <summary>Bulk Set (V2).</summary>
    public const byte BulkSet = 0x07;
    /// <summary>Bulk Get (V2).</summary>
    public const byte BulkGet = 0x08;
    /// <summary>Bulk Report (V2).</summary>
    public const byte BulkReport = 0x09;
    /// <summary>Name Get (V3).</summary>
    public const byte NameGet = 0x0A;
    /// <summary>Name Report (V3).</summary>
    public const byte NameReport = 0x0B;
    /// <summary>Info Get (V3).</summary>
    public const byte InfoGet = 0x0C;
    /// <summary>Info Report (V3).</summary>
    public const byte InfoReport = 0x0D;
    /// <summary>Properties Get (V3).</summary>
    public const byte PropertiesGet = 0x0E;
    /// <summary>Properties Report (V3).</summary>
    public const byte PropertiesReport = 0x0F;

    /// <summary>The value of a parameter (property = parameter number), or of a partial parameter (key = bit mask).</summary>
    public static ValueId ParamValue(int parameter, long? bitMask = null, byte endpoint = 0) =>
        new(CommandClasses.Configuration, endpoint, Cch.Key(parameter),
            bitMask is { } m ? m.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);

    /// <summary>
    /// Internal value holding what the V3+ interview discovered: an
    /// <see cref="IReadOnlyDictionary{TKey, TValue}"/> of <see cref="ConfigurationParameterInfo"/> by parameter number.
    /// CL.DeviceProtocols-specific: zwave-js keeps this in the parameter metadata.
    /// </summary>
    public static ValueId ParameterInfoValue(byte endpoint = 0) => new(CommandClasses.Configuration, endpoint, "parameterInformation");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Configuration, 4, new Dictionary<byte, CcParser>
    {
        [DefaultReset] = (_, _) => new ConfigurationDefaultReset(),
        [Set] = ConfigurationSet.Parse,
        [Get] = ConfigurationGet.Parse,
        [Report] = ConfigurationReport.Parse,
        [BulkSet] = ConfigurationBulkSet.Parse,
        [BulkGet] = ConfigurationBulkGet.Parse,
        [BulkReport] = ConfigurationBulkReport.Parse,
        [NameGet] = ConfigurationNameGet.Parse,
        [NameReport] = ConfigurationNameReport.Parse,
        [InfoGet] = ConfigurationInfoGet.Parse,
        [InfoReport] = ConfigurationInfoReport.Parse,
        [PropertiesGet] = ConfigurationPropertiesGet.Parse,
        [PropertiesReport] = ConfigurationPropertiesReport.Parse,
    })
    {
        Interviewer = new ConfigurationInterviewer(),
        // zwave-js ConfigurationCCAPI setValue: the parameter's known value size and format are used, and a partial
        // value is combined with the stored values of the parameter's other bit fields.
        SetValue = (id, value, options) =>
        {
            if (ParseParameter(id) is not { } parameter) return null;
            var number = Cch.ToNumber(value);
            if (number != Math.Floor(number)) throw new ArgumentException($"The value {number} is not valid for configuration parameters!");
            var stored = options.StoredValues;
            var info = (stored?.GetValueOrDefault(ParameterInfoValue(id.Endpoint)) as IReadOnlyDictionary<int, ConfigurationParameterInfo>)?.GetValueOrDefault(parameter);
            var format = info?.Format ?? ConfigValueFormat.SignedInteger;
            long target;
            if (id.PropertyKey is { } key)
            {
                var mask = long.Parse(key, System.Globalization.CultureInfo.InvariantCulture);
                var (min, max) = PartialLimits(mask, info?.SignedBitMasks.Contains(mask) == true);
                if (number < min || number > max) throw new ArgumentException($"The value {number} does not fit the bit field 0x{mask:x} of parameter {parameter}.");
                var others = (info?.BitMasks ?? []).Concat(stored?.Keys
                        .Where(k => k.CommandClass == CommandClasses.Configuration && k.Endpoint == id.Endpoint && k.Property == id.Property && k.PropertyKey is not null)
                        .Select(k => long.Parse(k.PropertyKey!, System.Globalization.CultureInfo.InvariantCulture)) ?? [])
                    .Where(m => m != mask).Distinct();
                target = 0;
                foreach (var other in others)
                {
                    // Unknown bits would be written as 0: refuse instead of changing settings nobody asked to change.
                    if (stored?.GetValueOrDefault(ParamValue(parameter, other, id.Endpoint)) is not { } otherValue)
                        throw new ArgumentException($"Read parameter {parameter} first: its other bit fields are not known and would be overwritten.");
                    target = EncodePartial(target, Convert.ToInt64(otherValue, System.Globalization.CultureInfo.InvariantCulture), other);
                }
                target = EncodePartial(target, (long)number, mask);
                format = ConfigValueFormat.UnsignedInteger; // partial parameters are unsigned (zwave-js)
            }
            else
            {
                target = (long)number;
            }
            var signed = format == ConfigValueFormat.SignedInteger;
            var size = info?.ValueSize is >= 1 and <= 4 and var known ? known : MinIntegerSize(target, signed)
                ?? throw new ArgumentException($"The value {target} is not valid for configuration parameters!");
            var (lo, hi) = IntegerLimits(size, signed);
            if (target < lo || target > hi)
                throw new ArgumentException($"The value {target} does not fit parameter {parameter} ({size} byte(s), {(signed ? "signed" : "unsigned")}).");
            // Parameters above 255 can only be set with Bulk Set
            return parameter > 255
                ? new ConfigurationBulkSet([parameter], [target], size, format, handshake: true)
                : new ConfigurationSet(parameter, target, size, format);
        },
        PollValue = id =>
        {
            if (ParseParameter(id) is not { } parameter) return null;
            // Two-byte parameter numbers can only be read with Bulk Get
            return parameter > 255 ? new ConfigurationBulkGet([parameter]) : new ConfigurationGet(parameter);
        },
    };

    private static int? ParseParameter(ValueId id) =>
        int.TryParse(id.Property, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var p)
        && p is >= 0 and <= 0xFFFF ? p : null;

    /// <summary>The smallest size (1, 2 or 4) that holds <paramref name="value"/>, or null (zwave-js <c>getMinIntegerSize</c>).</summary>
    public static int? MinIntegerSize(long value, bool signed)
    {
        if (signed)
        {
            if (value is >= sbyte.MinValue and <= sbyte.MaxValue) return 1;
            if (value is >= short.MinValue and <= short.MaxValue) return 2;
            if (value is >= int.MinValue and <= int.MaxValue) return 4;
            return null;
        }
        if (value < 0) return null;
        if (value <= byte.MaxValue) return 1;
        if (value <= ushort.MaxValue) return 2;
        if (value <= uint.MaxValue) return 4;
        return null;
    }

    /// <summary>Whether <paramref name="value"/> can be encoded with this size and format.</summary>
    public static bool IsSafeValue(long value, int size, ConfigValueFormat format)
    {
        if (size is < 1 or > 4) return false;
        if (format == ConfigValueFormat.SignedInteger)
        {
            var limit = 1L << (8 * size - 1);
            return value >= -limit && value < limit;
        }
        return value >= 0 && value < (1L << (8 * size));
    }

    /// <summary>The integer limits for a size (zwave-js <c>getIntegerLimits</c>).</summary>
    public static (long Min, long Max) IntegerLimits(int size, bool signed) => signed
        ? (-(1L << (8 * size - 1)), (1L << (8 * size - 1)) - 1)
        : (0, (1L << (8 * size)) - 1);

    /// <summary>Extracts a partial value from a full value (zwave-js <c>parsePartial</c>).</summary>
    public static long ParsePartial(long value, long bitMask, bool signed)
    {
        var shift = MinShift(bitMask);
        var width = BitMaskWidth(bitMask);
        var ret = (value & bitMask) >> shift;
        if (signed && (ret & (1L << (width - 1))) != 0) ret = ~(~ret & (bitMask >> shift));
        return ret;
    }

    /// <summary>The numbers that fit a partial value: with a sign when it has more than one bit and is not unsigned (zwave-js <c>isSignedPartial</c>).</summary>
    public static (long Min, long Max) PartialLimits(long bitMask, bool signed)
    {
        var width = BitMaskWidth(bitMask);
        return signed && width > 1 ? (-(1L << (width - 1)), (1L << (width - 1)) - 1) : (0, (1L << width) - 1);
    }

    /// <summary>Whether a partial value has a sign: it has more than one bit, and is not marked as unsigned.</summary>
    public static bool IsSignedPartial(long bitMask, bool unsigned) => !unsigned && BitMaskWidth(bitMask) > 1;

    /// <summary>Puts a partial value into a full value (zwave-js <c>encodePartial</c>).</summary>
    public static long EncodePartial(long fullValue, long partialValue, long bitMask) =>
        ((fullValue & ~bitMask) | ((partialValue << MinShift(bitMask)) & bitMask)) & 0xFFFF_FFFFL;

    private static int MinShift(long mask)
    {
        if (mask == 0) return 0;
        var shift = 0;
        while ((mask & 1) == 0) { mask >>= 1; shift++; }
        return shift;
    }

    private static int BitMaskWidth(long mask)
    {
        mask >>= MinShift(mask);
        var width = 0;
        while (mask != 0) { mask >>= 1; width++; }
        return width;
    }

    internal static long ReadValue(ReadOnlySpan<byte> data, int size, ConfigValueFormat format)
    {
        if (data.Length < size) throw new PayloadTooShortException(size, data.Length);
        long raw = CcEncoding.ReadUnsigned(data, size);
        return format == ConfigValueFormat.SignedInteger ? ToSigned(raw, size) : raw;
    }

    internal static long ToSigned(long raw, int size)
    {
        var bits = 8 * size;
        raw &= (1L << bits) - 1;
        return (raw & (1L << (bits - 1))) != 0 ? raw - (1L << bits) : raw;
    }

    internal static long ToUnsigned(long value, int size) => value & ((1L << (8 * size)) - 1);

    internal static void WriteValue(PayloadWriter writer, long value, int size)
    {
        for (var i = size - 1; i >= 0; i--) writer.Byte((byte)(value >> (8 * i)));
    }

    internal static void EnsureSafe(long value, int parameter, int size, ConfigValueFormat format)
    {
        if (!IsSafeValue(value, size, format))
            throw new ArgumentException($"The value {value} is invalid for configuration parameter {parameter} (size = {size}, format = {format})!");
    }

    internal static bool IsConsecutive(IReadOnlyList<int> values)
    {
        for (var i = 1; i < values.Count; i++)
            if (values[i] != values[i - 1] + 1) return false;
        return true;
    }

    /// <summary>
    /// Removes control characters from text received from a node and cuts it at the first NUL
    /// (zwave-js <c>stripControlCharacters</c>).
    /// </summary>
    internal static string StripControlCharacters(string text, bool keepNewlines)
    {
        var nul = text.IndexOf('\0');
        if (nul >= 0) text = text[..nul];
        if (keepNewlines) text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (keepNewlines && c == '\n') { sb.Append(c); continue; }
            int code = c;
            if (code is <= 0x1F or (>= 0x7F and <= 0x9F) or 0x061C or 0x200E or 0x200F or 0x2028 or 0x2029
                or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069)) continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// The value updates for a reported raw (signed) value of a known parameter: re-interpreted with its format and split
    /// into partial values for bit fields.
    /// </summary>
    internal static IEnumerable<ValueUpdate> KnownParameterValues(ConfigurationParameterInfo info, long reported, int reportedSize, byte endpoint)
    {
        var value = info.Format == ConfigValueFormat.SignedInteger ? reported : ToUnsigned(reported, reportedSize);
        return info.BitMasks.Count == 0
            ? [new ValueUpdate(ParamValue(info.Parameter, null, endpoint), value)]
            : info.BitMasks.Select(mask => new ValueUpdate(ParamValue(info.Parameter, mask, endpoint), ParsePartial(value, mask, info.SignedBitMasks.Contains(mask))));
    }

    /// <summary>
    /// Stores a reported raw (signed) value of a discovered parameter the way zwave-js persists it: re-interpreted
    /// with the discovered format and split into partial values for bit fields.
    /// </summary>
    internal static void StoreDiscoveredValue(ICcInterviewContext ctx, ConfigurationParameterInfo info, long reported, int reportedSize)
    {
        var value = info.Format == ConfigValueFormat.SignedInteger ? reported : ToUnsigned(reported, reportedSize);
        if (info.BitMasks.Count > 0)
        {
            foreach (var mask in info.BitMasks)
                ctx.SetValue(ParamValue(info.Parameter, mask, ctx.EndpointIndex), ParsePartial(value, mask, info.SignedBitMasks.Contains(mask)));
        }
        else if (value != reported)
        {
            ctx.SetValue(ParamValue(info.Parameter, null, ctx.EndpointIndex), value);
        }
    }

    /// <summary>The interview: V3+ parameter discovery, then the values of discovered parameters.</summary>
    private sealed class ConfigurationInterviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("Interviewing Configuration...");
            if (ctx.Version >= 3 && ctx.Device?.KnowsAllSettings != true)
            {
                ctx.Log("finding first configuration parameter...");
                var param0 = await ctx.GetAsync(new ConfigurationPropertiesGet(0), ct).ConfigureAwait(false);
                if (param0.IsFailure)
                {
                    ctx.Log("Finding first configuration parameter timed out, skipping interview...");
                    return Result.Success();
                }
                var param = param0.Value!.NextParameter;
                if (param == 0)
                {
                    ctx.Log("didn't report any config params, trying #1 just to be sure...");
                    param = 1;
                }

                var infos = new Dictionary<int, ConfigurationParameterInfo>();
                while (param > 0)
                {
                    ctx.Log($"querying parameter #{param} information...");
                    var propsResult = await ctx.GetAsync(new ConfigurationPropertiesGet(param), ct).ConfigureAwait(false);
                    if (propsResult.IsFailure)
                    {
                        ctx.Log($"Querying parameter #{param} information timed out, skipping scan...");
                        break;
                    }
                    var props = propsResult.Value!;
                    if (props.ValueSize == 0)
                    {
                        ctx.Log($"Parameter #{param} is unsupported. Next parameter: {props.NextParameter}");
                    }
                    else
                    {
                        string? name = null, description = null;
                        var quirks = ctx.CcContext.GetQuirks(ctx.NodeId);
                        if (!quirks.NoParameterNames)
                        {
                            var nameResult = await ctx.GetAsync(new ConfigurationNameGet(param), ct).ConfigureAwait(false);
                            if (nameResult.IsSuccess) name = nameResult.Value!.Name;
                        }
                        if (!quirks.NoParameterInfo)
                        {
                            var infoResult = await ctx.GetAsync(new ConfigurationInfoGet(param), ct).ConfigureAwait(false);
                            if (infoResult.IsSuccess) description = infoResult.Value!.Info;
                        }
                        infos[param] = StoreParameterMetadata(ctx, props, name, description);
                        ctx.Log($"received information for parameter #{param}: name = {name}, format = {props.ValueFormat}, " +
                                $"size = {props.ValueSize} bytes, min = {props.MinValue}, max = {props.MaxValue}, default = {props.DefaultValue}");
                    }

                    // Some devices report their parameter 1 instead of 0 as the next one when reaching the end.
                    if (props.NextParameter > param) param = props.NextParameter;
                    else break;
                }
                ctx.SetValue(ParameterInfoValue(ctx.EndpointIndex), infos);
            }
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            if (ctx.Version < 3)
            {
                ctx.Log("ConfigurationCC: skipping interview because CC version is < 3 and there is no config file");
                return Result.Success();
            }
            if (ctx.GetValue(ParameterInfoValue(ctx.EndpointIndex)) is not IReadOnlyDictionary<int, ConfigurationParameterInfo> infos)
                return Result.Success();
            foreach (var (param, info) in infos.OrderBy(kv => kv.Key))
            {
                if (ctx.Device?.CanRead(ParamValue(param, null, ctx.EndpointIndex)) == false) continue;
                ctx.Log($"querying parameter #{param} value...");
                if (param > 255)
                {
                    // Two-byte parameter numbers can only be read with Bulk Get
                    var bulk = await ctx.GetAsync(new ConfigurationBulkGet([param]), ct).ConfigureAwait(false);
                    if (bulk.IsSuccess && bulk.Value!.Values.TryGetValue(param, out var v))
                        StoreDiscoveredValue(ctx, info, v, bulk.Value.ValueSize);
                }
                else
                {
                    var report = await ctx.GetAsync(new ConfigurationGet(param), ct).ConfigureAwait(false);
                    if (report.IsSuccess) StoreDiscoveredValue(ctx, info, report.Value!.Value, report.Value.ValueSize);
                    else ctx.Log($"received no value for parameter #{param}");
                }
            }
            return Result.Success();
        }

        private static ConfigurationParameterInfo StoreParameterMetadata(ICcInterviewContext ctx, ConfigurationPropertiesReport props,
            string? name, string? description)
        {
            // The option fields only exist in V4+ reports.
            var v4 = ctx.Version >= 4;
            bool? altersCapabilities = v4 ? props.AltersCapabilities : null;
            bool? isReadonly = v4 ? props.IsReadonly : null;
            bool? isAdvanced = v4 ? props.IsAdvanced : null;
            bool? noBulkSupport = v4 ? props.NoBulkSupport : null;
            var baseMeta = new ValueMetadata { Kind = ValueKind.Number, Readable = true, Writeable = isReadonly != true, AllowManualEntry = true };

            List<long> masks = [];
            if (props.ValueFormat != ConfigValueFormat.BitField)
            {
                ctx.SetMetadata(ParamValue(props.Parameter, null, ctx.EndpointIndex), baseMeta with
                {
                    Label = name,
                    Description = description,
                    Min = props.MinValue,
                    Max = props.MaxValue,
                    Default = props.DefaultValue,
                });
            }
            else
            {
                // Bit fields are split into single-bit partial parameters
                var bits = props.MaxValue ?? 0;
                string? firstLabel = null;
                for (long mask = 1; mask <= bits; mask *= 2)
                {
                    if ((mask & bits) == 0) continue;
                    masks.Add(mask);
                    string? label = null;
                    if (name is not null)
                    {
                        label = $"{name} - {mask}";
                        if ((mask & (mask - 1)) == 0) label += $" (bit {System.Numerics.BitOperations.Log2((ulong)mask)})";
                    }
                    // The description goes on the first partial; the others refer to it
                    var partialDescription = description is null ? null : firstLabel is null ? description : $"Refer to {firstLabel}";
                    firstLabel ??= label ?? $"parameter {props.Parameter} - {mask}";
                    ctx.SetMetadata(ParamValue(props.Parameter, mask, ctx.EndpointIndex), baseMeta with
                    {
                        Label = label,
                        Description = partialDescription,
                        Min = 0,
                        Max = 1,
                        Default = ((props.DefaultValue ?? 0) & mask) != 0 ? 1L : 0L,
                    });
                }
            }
            return new ConfigurationParameterInfo(props.Parameter, props.ValueSize, props.ValueFormat, isAdvanced, noBulkSupport,
                altersCapabilities, masks);
        }
    }
}

/// <summary>Resets all parameters to their defaults (V4).</summary>
public sealed class ConfigurationDefaultReset : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.DefaultReset;
}

/// <summary>Asks for the value of a parameter (1–255; larger ones need Bulk Get).</summary>
/// <param name="parameter">The parameter.</param>
/// <param name="allowUnexpectedResponse">Accept a report for another parameter (a hint for the first one).</param>
public sealed class ConfigurationGet(int parameter, bool allowUnexpectedResponse = false) : CcGet<ConfigurationReport>
{
    /// <summary>The parameter.</summary>
    public int Parameter { get; } = parameter is >= 0 and <= 255 ? parameter : throw new ArgumentOutOfRangeException(nameof(parameter));

    /// <summary>Whether a report for another parameter is accepted.</summary>
    public bool AllowUnexpectedResponse => allowUnexpectedResponse;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.Get;

    /// <inheritdoc/>
    protected override bool Matches(ConfigurationReport report) => report.Parameter == Parameter || allowUnexpectedResponse;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)Parameter);

    internal static ConfigurationGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>Sets a parameter, or resets it to its default.</summary>
public sealed class ConfigurationSet : CommandClass
{
    /// <summary>Sets <paramref name="parameter"/> to <paramref name="value"/>. Throws when the value does not fit.</summary>
    /// <param name="parameter">The parameter (1–255).</param>
    /// <param name="value">The value.</param>
    /// <param name="valueSize">Size in bytes (1, 2 or 4).</param>
    /// <param name="valueFormat">How the value is encoded.</param>
    public ConfigurationSet(int parameter, long value, int valueSize, ConfigValueFormat valueFormat = ConfigValueFormat.SignedInteger)
        : this(parameter, false, value, valueSize, valueFormat)
    {
        ConfigurationCc.EnsureSafe(value, parameter, valueSize, valueFormat);
    }

    private ConfigurationSet(int parameter, bool resetToDefault, long? value, int? valueSize, ConfigValueFormat? valueFormat)
    {
        if (parameter is < 0 or > 255) throw new ArgumentOutOfRangeException(nameof(parameter));
        Parameter = parameter;
        ResetToDefault = resetToDefault;
        Value = value;
        ValueSize = valueSize;
        ValueFormat = valueFormat;
    }

    /// <summary>Resets <paramref name="parameter"/> to its default (V4; must not be sent to V3 and below).</summary>
    public static ConfigurationSet Reset(int parameter) => new(parameter, true, null, null, null);

    /// <summary>The parameter.</summary>
    public int Parameter { get; }

    /// <summary>Reset to default instead of setting a value.</summary>
    public bool ResetToDefault { get; }

    /// <summary>The value (null when resetting). Parsed values are signed.</summary>
    public new long? Value { get; }

    /// <summary>Value size.</summary>
    public int? ValueSize { get; }

    /// <summary>Value format (null for parsed commands and resets).</summary>
    public ConfigValueFormat? ValueFormat { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var size = ResetToDefault ? 1 : ValueSize!.Value;
        writer.Byte((byte)Parameter).Byte((byte)((ResetToDefault ? 0x80 : 0) | (size & 0x07)));
        ConfigurationCc.WriteValue(writer, ResetToDefault ? 0 : Value!.Value, size);
    }

    internal static ConfigurationSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var parameter = r.ReadByte();
        var flags = r.ReadByte();
        var reset = (flags & 0x80) != 0;
        var size = flags & 0x07;
        if (size is < 1 or > 4) throw new ArgumentException($"Invalid value size {size}");
        var value = ConfigurationCc.ReadValue(r.ReadBytes(size), size, ConfigValueFormat.SignedInteger);
        return new ConfigurationSet(parameter, reset, value, size, null);
    }
}

/// <summary>The value of a parameter. Values are read as signed integers, as the spec says.</summary>
/// <param name="parameter">The parameter.</param>
/// <param name="value">The value.</param>
/// <param name="valueSize">Size in bytes.</param>
/// <param name="valueFormat">Format used for serializing (signed by default).</param>
public sealed class ConfigurationReport(int parameter, long value, int valueSize, ConfigValueFormat valueFormat = ConfigValueFormat.SignedInteger)
    : CommandClass
{
    private byte _ccVersion;

    /// <summary>The parameter.</summary>
    public int Parameter => parameter;

    /// <summary>The value.</summary>
    public new long Value => value;

    /// <summary>Format used for serializing.</summary>
    public ConfigValueFormat ValueFormat => valueFormat;

    /// <summary>Value size.</summary>
    public int ValueSize => valueSize;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)parameter).Byte((byte)(valueSize & 0x07));
        ConfigurationCc.WriteValue(writer, value, valueSize);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        // On V1/V2 this report is the only way to learn the value size: store integer limits as metadata.
        // On V3+ the interview stores the metadata, so the report must not replace it.
        ValueMetadata? meta = null;
        if (_ccVersion is > 0 and < 3)
        {
            var (min, max) = ConfigurationCc.IntegerLimits(valueSize, signed: true);
            meta = new ValueMetadata { Kind = ValueKind.Number, Writeable = true, Min = min, Max = max };
        }
        yield return new ValueUpdate(ConfigurationCc.ParamValue(parameter, null, EndpointIndex), value, meta);
    }

    /// <summary>
    /// The values, with access to stored values (zwave-js <c>ConfigurationCCReport.persistValues</c>): with a known
    /// format the value is read unsigned where it should be, and a parameter with bit fields is stored as its partial
    /// values. Below version 3 the value size is remembered, since no other command tells it.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        ArgumentNullException.ThrowIfNull(storedValue);
        var infos = storedValue(ConfigurationCc.ParameterInfoValue(EndpointIndex)) as IReadOnlyDictionary<int, ConfigurationParameterInfo>;
        if (infos?.GetValueOrDefault(parameter) is { } info) return ConfigurationCc.KnownParameterValues(info, value, valueSize, EndpointIndex);
        if (_ccVersion is not (> 0 and < 3)) return GetValues();
        var extended = infos is null ? [] : new Dictionary<int, ConfigurationParameterInfo>(infos);
        extended[parameter] = new ConfigurationParameterInfo(parameter, valueSize, ConfigValueFormat.SignedInteger, null, null, null, []);
        return GetValues().Append(new ValueUpdate(ConfigurationCc.ParameterInfoValue(EndpointIndex), extended));
    }

    internal static ConfigurationReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var parameter = r.ReadByte();
        var size = r.ReadByte() & 0x07;
        if (size is < 1 or > 4) throw new ArgumentException($"Invalid value size {size}");
        var value = ConfigurationCc.ReadValue(r.ReadBytes(size), size, ConfigValueFormat.SignedInteger);
        return new ConfigurationReport(parameter, value, size)
        {
            _ccVersion = Group1Helpers.EffectiveVersion(context, frame, 4),
        };
    }
}

/// <summary>Sets (or resets) consecutive parameters at once (V2). With handshake the node answers with a Bulk Report.</summary>
public sealed class ConfigurationBulkSet : CommandClass
{
    /// <summary>Sets consecutive <paramref name="parameters"/> to <paramref name="values"/>.</summary>
    /// <param name="parameters">Consecutive parameters (non-empty).</param>
    /// <param name="values">One value per parameter.</param>
    /// <param name="valueSize">Size in bytes for every value.</param>
    /// <param name="valueFormat">Format for every value.</param>
    /// <param name="handshake">Ask for a Bulk Report as confirmation.</param>
    public ConfigurationBulkSet(IReadOnlyList<int> parameters, IReadOnlyList<long> values, int valueSize,
        ConfigValueFormat valueFormat = ConfigValueFormat.SignedInteger, bool handshake = false)
        : this(parameters, false, values, valueSize, valueFormat, handshake)
    {
        if (values.Count != parameters.Count) throw new ArgumentException("One value per parameter is required.", nameof(values));
        for (var i = 0; i < values.Count; i++) ConfigurationCc.EnsureSafe(values[i], parameters[i], valueSize, valueFormat);
    }

    private ConfigurationBulkSet(IReadOnlyList<int> parameters, bool resetToDefault, IReadOnlyList<long> values, int valueSize,
        ConfigValueFormat valueFormat, bool handshake)
    {
        if (parameters.Count < 1) throw new ArgumentException("In a ConfigurationCC.BulkSet, parameters must be a non-empty array", nameof(parameters));
        if (!ConfigurationCc.IsConsecutive(parameters))
            throw new ArgumentException("A ConfigurationCC.BulkSet can only be used for consecutive parameters", nameof(parameters));
        Parameters = parameters;
        ResetToDefault = resetToDefault;
        Values = values;
        ValueSize = valueSize;
        ValueFormat = valueFormat;
        Handshake = handshake;
    }

    /// <summary>Resets consecutive <paramref name="parameters"/> to their defaults.</summary>
    public static ConfigurationBulkSet Reset(IReadOnlyList<int> parameters, bool handshake = false) =>
        new(parameters, true, [.. parameters.Select(_ => 0L)], 1, ConfigValueFormat.SignedInteger, handshake);

    /// <summary>The parameters.</summary>
    public IReadOnlyList<int> Parameters { get; }

    /// <summary>Reset to defaults.</summary>
    public bool ResetToDefault { get; }

    /// <summary>The values (zeros when resetting).</summary>
    public IReadOnlyList<long> Values { get; }

    /// <summary>Value size.</summary>
    public int ValueSize { get; }

    /// <summary>Value format.</summary>
    public ConfigValueFormat ValueFormat { get; }

    /// <summary>Whether a Bulk Report is requested.</summary>
    public bool Handshake { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.BulkSet;

    /// <inheritdoc/>
    public override bool ExpectsReport => Handshake;

    /// <inheritdoc/>
    public override bool IsExpectedReport(CommandClass received) => Handshake && received is ConfigurationBulkReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var size = ResetToDefault ? 1 : ValueSize;
        writer.UInt16((ushort)Parameters[0]).Byte((byte)Parameters.Count)
            .Byte((byte)((ResetToDefault ? 0x80 : 0) | (Handshake ? 0x40 : 0) | (size & 0x07)));
        if (!ResetToDefault)
            foreach (var v in Values) ConfigurationCc.WriteValue(writer, v, size);
        else
            for (var i = 0; i < Parameters.Count; i++) writer.Byte(0);
    }

    internal static ConfigurationBulkSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var first = r.ReadUInt16();
        var count = r.ReadByte();
        var flags = r.ReadByte();
        var reset = (flags & 0x80) != 0;
        var handshake = (flags & 0x40) != 0;
        var size = flags & 0x07;
        if (count == 0 || first + count > 0x10000) throw new ArgumentException("Invalid parameter range");
        if (size is < 1 or > 4) throw new ArgumentException($"Invalid value size {size}");
        int[] parameters = [.. Enumerable.Range(first, count)];
        if (reset) return Reset(parameters, handshake);
        var values = new long[count];
        for (var i = 0; i < count; i++) values[i] = ConfigurationCc.ReadValue(r.ReadBytes(size), size, ConfigValueFormat.SignedInteger);
        return new ConfigurationBulkSet(parameters, false, values, size, ConfigValueFormat.SignedInteger, handshake);
    }
}

/// <summary>Asks for the values of consecutive parameters (V2).</summary>
public sealed class ConfigurationBulkGet : CcGet<ConfigurationBulkReport>
{
    /// <summary>Asks for <paramref name="parameters"/> (sorted; must be consecutive).</summary>
    /// <param name="parameters">The parameters.</param>
    public ConfigurationBulkGet(IEnumerable<int> parameters)
    {
        Parameters = [.. parameters.Order()];
        if (Parameters.Count == 0 || !ConfigurationCc.IsConsecutive(Parameters))
            throw new ArgumentException("A ConfigurationCC.BulkGet can only be used for consecutive parameters", nameof(parameters));
    }

    /// <summary>The parameters.</summary>
    public IReadOnlyList<int> Parameters { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.BulkGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.UInt16((ushort)Parameters[0]).Byte((byte)Parameters.Count);

    internal static ConfigurationBulkGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var first = r.ReadUInt16();
        var count = r.ReadByte();
        if (count == 0 || first + count > 0x10000) throw new ArgumentException("Invalid parameter range");
        return new ConfigurationBulkGet(Enumerable.Range(first, count));
    }
}

/// <summary>
/// The values of consecutive parameters (V2), read as signed integers. Long answers are split into several reports
/// (<see cref="ReportsToFollow"/>); each one carries its own parameters, so their values can be stored as they arrive.
/// <see cref="Merge"/> combines them.
/// </summary>
/// <param name="values">Values by parameter.</param>
/// <param name="valueSize">Size of every value.</param>
/// <param name="reportsToFollow">Reports still to come.</param>
/// <param name="defaultValues">The values are the defaults.</param>
/// <param name="isHandshakeResponse">Answer to a Bulk Set with handshake.</param>
public sealed class ConfigurationBulkReport(IReadOnlyDictionary<int, long> values, int valueSize, byte reportsToFollow = 0,
    bool defaultValues = false, bool isHandshakeResponse = false) : CommandClass, IPartialReport
{
    int IPartialReport.PartialSession => 0;

    CommandClass IPartialReport.Merge(IReadOnlyList<CommandClass> segments) => Merge([.. segments.Cast<ConfigurationBulkReport>()]);

    /// <summary>Values by parameter.</summary>
    public IReadOnlyDictionary<int, long> Values => values;

    /// <summary>Value size.</summary>
    public int ValueSize => valueSize;

    /// <summary>Reports still to come.</summary>
    public byte ReportsToFollow => reportsToFollow;

    /// <summary>The values are defaults.</summary>
    public bool DefaultValues => defaultValues;

    /// <summary>Answer to a Bulk Set with handshake.</summary>
    public bool IsHandshakeResponse => isHandshakeResponse;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.BulkReport;

    /// <summary>Combines the segments of a multi-report answer (in order; later segments win).</summary>
    public static ConfigurationBulkReport Merge(IReadOnlyList<ConfigurationBulkReport> segments)
    {
        var merged = new Dictionary<int, long>();
        foreach (var s in segments)
            foreach (var (p, v) in s.Values) merged[p] = v;
        var last = segments[^1];
        return last.AddressedLike(new ConfigurationBulkReport(merged, last.ValueSize, 0, last.DefaultValues, last.IsHandshakeResponse));
    }

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        int[] parameters = [.. values.Keys.Order()];
        if (parameters.Length > 0 && !ConfigurationCc.IsConsecutive(parameters))
            throw new ArgumentException("ConfigurationCCBulkReport requires consecutive parameters");
        writer.UInt16((ushort)(parameters.Length > 0 ? parameters[0] : 0)).Byte((byte)parameters.Length).Byte(reportsToFollow)
            .Byte((byte)((valueSize & 0x07) | (defaultValues ? 0x80 : 0) | (isHandshakeResponse ? 0x40 : 0)));
        foreach (var p in parameters)
        {
            var v = values[p];
            ConfigurationCc.EnsureSafe(v, p, valueSize, v < 0 ? ConfigValueFormat.SignedInteger : ConfigValueFormat.UnsignedInteger);
            ConfigurationCc.WriteValue(writer, v, valueSize);
        }
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues() =>
        values.Select(kv => new ValueUpdate(Value(Cch.Key(kv.Key)), kv.Value));

    /// <summary>
    /// The values, with access to stored values: parameters with a known format are read unsigned where they should be, and
    /// parameters with bit fields are stored as their partial values.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        ArgumentNullException.ThrowIfNull(storedValue);
        var infos = storedValue(ConfigurationCc.ParameterInfoValue(EndpointIndex)) as IReadOnlyDictionary<int, ConfigurationParameterInfo>;
        return values.SelectMany(kv => infos?.GetValueOrDefault(kv.Key) is { } info
            ? ConfigurationCc.KnownParameterValues(info, kv.Value, valueSize, EndpointIndex)
            : [new ValueUpdate(ConfigurationCc.ParamValue(kv.Key, null, EndpointIndex), kv.Value)]);
    }

    internal static ConfigurationBulkReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var first = r.ReadUInt16();
        var count = r.ReadByte();
        var toFollow = r.ReadByte();
        var flags = r.ReadByte();
        var size = flags & 0x07;
        // The value size is irrelevant if no parameters are reported
        if (count != 0 && size is not (1 or 2 or 4)) throw new ArgumentException($"Invalid value size {size}");
        var values = new Dictionary<int, long>();
        for (var i = 0; i < count; i++)
            values[first + i] = ConfigurationCc.ReadValue(r.ReadBytes(size), size, ConfigValueFormat.SignedInteger);
        return new ConfigurationBulkReport(values, size, toFollow, (flags & 0x80) != 0, (flags & 0x40) != 0);
    }
}

/// <summary>Asks for the name of a parameter (V3).</summary>
/// <param name="parameter">The parameter.</param>
public sealed class ConfigurationNameGet(int parameter) : CcGet<ConfigurationNameReport>
{
    /// <summary>The parameter.</summary>
    public int Parameter => parameter;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.NameGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt16((ushort)parameter);

    internal static ConfigurationNameGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadUInt16());
}

/// <summary>
/// The name of a parameter (V3), possibly split over several reports (<see cref="ReportsToFollow"/>); see
/// <see cref="Merge"/>. The interview stores it as the parameter's label.
/// </summary>
/// <param name="parameter">The parameter.</param>
/// <param name="name">The name (this segment).</param>
/// <param name="reportsToFollow">Reports still to come.</param>
public sealed class ConfigurationNameReport(int parameter, string name, byte reportsToFollow = 0) : CommandClass, IPartialReport
{
    int IPartialReport.PartialSession => parameter;

    CommandClass IPartialReport.Merge(IReadOnlyList<CommandClass> segments) => Merge([.. segments.Cast<ConfigurationNameReport>()]);

    private string? _rawName;

    /// <summary>The parameter.</summary>
    public int Parameter => parameter;

    /// <summary>The name, without control characters.</summary>
    public string Name => name;

    /// <summary>Reports still to come.</summary>
    public byte ReportsToFollow => reportsToFollow;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.NameReport;

    /// <summary>Concatenates the segments of a name (control characters are stripped from the whole).</summary>
    public static ConfigurationNameReport Merge(IReadOnlyList<ConfigurationNameReport> segments)
    {
        var text = ConfigurationCc.StripControlCharacters(string.Concat(segments.Select(s => s._rawName ?? s.Name)), keepNewlines: false);
        var last = segments[^1];
        return last.AddressedLike(new ConfigurationNameReport(last.Parameter, text));
    }

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.UInt16((ushort)parameter).Byte(reportsToFollow).Bytes(Encoding.UTF8.GetBytes(name));

    internal static ConfigurationNameReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var parameter = r.ReadUInt16();
        var toFollow = r.ReadByte();
        // If more reports follow, the name must at least be one byte
        if (toFollow > 0 && r.Remaining < 1) throw new PayloadTooShortException(4, 3);
        var raw = Encoding.UTF8.GetString(r.ReadRest());
        return new ConfigurationNameReport(parameter, ConfigurationCc.StripControlCharacters(raw, keepNewlines: false), toFollow) { _rawName = raw };
    }
}

/// <summary>Asks for the description of a parameter (V3).</summary>
/// <param name="parameter">The parameter.</param>
public sealed class ConfigurationInfoGet(int parameter) : CcGet<ConfigurationInfoReport>
{
    /// <summary>The parameter.</summary>
    public int Parameter => parameter;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.InfoGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt16((ushort)parameter);

    internal static ConfigurationInfoGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadUInt16());
}

/// <summary>
/// The description of a parameter (V3), possibly split over several reports; see <see cref="Merge"/>. The interview
/// stores it as the parameter's description.
/// </summary>
/// <param name="parameter">The parameter.</param>
/// <param name="info">The description (this segment).</param>
/// <param name="reportsToFollow">Reports still to come.</param>
public sealed class ConfigurationInfoReport(int parameter, string info, byte reportsToFollow = 0) : CommandClass, IPartialReport
{
    int IPartialReport.PartialSession => parameter;

    CommandClass IPartialReport.Merge(IReadOnlyList<CommandClass> segments) => Merge([.. segments.Cast<ConfigurationInfoReport>()]);

    private string? _rawInfo;

    /// <summary>The parameter.</summary>
    public int Parameter => parameter;

    /// <summary>The description, without control characters (line feeds are kept).</summary>
    public string Info => info;

    /// <summary>Reports still to come.</summary>
    public byte ReportsToFollow => reportsToFollow;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.InfoReport;

    /// <summary>Concatenates the segments of a description.</summary>
    public static ConfigurationInfoReport Merge(IReadOnlyList<ConfigurationInfoReport> segments)
    {
        var text = ConfigurationCc.StripControlCharacters(string.Concat(segments.Select(s => s._rawInfo ?? s.Info)), keepNewlines: true);
        var last = segments[^1];
        return last.AddressedLike(new ConfigurationInfoReport(last.Parameter, text));
    }

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.UInt16((ushort)parameter).Byte(reportsToFollow).Bytes(Encoding.UTF8.GetBytes(info));

    internal static ConfigurationInfoReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var parameter = r.ReadUInt16();
        var toFollow = r.ReadByte();
        if (toFollow > 0 && r.Remaining < 1) throw new PayloadTooShortException(4, 3);
        var raw = Encoding.UTF8.GetString(r.ReadRest());
        return new ConfigurationInfoReport(parameter, ConfigurationCc.StripControlCharacters(raw, keepNewlines: true), toFollow) { _rawInfo = raw };
    }
}

/// <summary>Asks for the properties of a parameter and the next one (V3). Parameter 0 asks for the first parameter.</summary>
/// <param name="parameter">The parameter.</param>
public sealed class ConfigurationPropertiesGet(int parameter) : CcGet<ConfigurationPropertiesReport>
{
    /// <summary>The parameter.</summary>
    public int Parameter => parameter;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.PropertiesGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt16((ushort)parameter);

    internal static ConfigurationPropertiesGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadUInt16());
}

/// <summary>
/// The properties of a parameter (V3; the option flags are V4). A value size of 0 means the parameter does not exist.
/// The interview turns this into the parameter's metadata.
/// </summary>
public sealed class ConfigurationPropertiesReport : CommandClass
{
    /// <summary>Creates a report.</summary>
    /// <param name="parameter">The parameter.</param>
    /// <param name="valueSize">Value size (0: unassigned).</param>
    /// <param name="valueFormat">Value format.</param>
    /// <param name="nextParameter">The next parameter (0: none).</param>
    /// <param name="minValue">Minimum (required when the size is not 0).</param>
    /// <param name="maxValue">Maximum (required when the size is not 0).</param>
    /// <param name="defaultValue">Default (required when the size is not 0).</param>
    /// <param name="altersCapabilities">Changing it alters capabilities (V4).</param>
    /// <param name="isReadonly">Read-only (V4).</param>
    /// <param name="isAdvanced">Advanced (V4).</param>
    /// <param name="noBulkSupport">No Bulk Set/Get support (V4).</param>
    public ConfigurationPropertiesReport(int parameter, int valueSize, ConfigValueFormat valueFormat, int nextParameter,
        long? minValue = null, long? maxValue = null, long? defaultValue = null, bool? altersCapabilities = null,
        bool? isReadonly = null, bool? isAdvanced = null, bool? noBulkSupport = null)
    {
        Parameter = parameter;
        ValueSize = valueSize;
        ValueFormat = valueFormat;
        NextParameter = nextParameter;
        if (valueSize > 0)
        {
            MinValue = minValue ?? throw new ArgumentException("The minimum value must be set when the value size is non-zero", nameof(minValue));
            MaxValue = maxValue ?? throw new ArgumentException("The maximum value must be set when the value size is non-zero", nameof(maxValue));
            DefaultValue = defaultValue ?? throw new ArgumentException("The default value must be set when the value size is non-zero", nameof(defaultValue));
        }
        AltersCapabilities = altersCapabilities;
        IsReadonly = isReadonly;
        IsAdvanced = isAdvanced;
        NoBulkSupport = noBulkSupport;
    }

    private ConfigurationPropertiesReport(int parameter, int valueSize, ConfigValueFormat valueFormat, int nextParameter, bool raw)
    {
        _ = raw;
        Parameter = parameter;
        ValueSize = valueSize;
        ValueFormat = valueFormat;
        NextParameter = nextParameter;
    }

    /// <summary>The parameter.</summary>
    public int Parameter { get; }

    /// <summary>Value size (0: the parameter does not exist).</summary>
    public int ValueSize { get; }

    /// <summary>Value format.</summary>
    public ConfigValueFormat ValueFormat { get; }

    /// <summary>Minimum.</summary>
    public long? MinValue { get; private init; }

    /// <summary>Maximum (for bit fields: the mask of the existing bits).</summary>
    public long? MaxValue { get; private init; }

    /// <summary>Default.</summary>
    public long? DefaultValue { get; private init; }

    /// <summary>The next parameter (0: none).</summary>
    public int NextParameter { get; }

    /// <summary>Changing it alters capabilities (V4).</summary>
    public bool? AltersCapabilities { get; private init; }

    /// <summary>Read-only (V4).</summary>
    public bool? IsReadonly { get; private init; }

    /// <summary>Advanced (V4).</summary>
    public bool? IsAdvanced { get; private init; }

    /// <summary>No Bulk Set/Get support (V4).</summary>
    public bool? NoBulkSupport { get; private init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Configuration;

    /// <inheritdoc/>
    public override byte Command => ConfigurationCc.PropertiesReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.UInt16((ushort)Parameter).Byte((byte)((AltersCapabilities == true ? 0x80 : 0) | (IsReadonly == true ? 0x40 : 0)
            | (((byte)ValueFormat & 0x07) << 3) | (ValueSize & 0x07)));
        if (ValueSize > 0)
        {
            ConfigurationCc.WriteValue(writer, MinValue!.Value, ValueSize);
            ConfigurationCc.WriteValue(writer, MaxValue!.Value, ValueSize);
            ConfigurationCc.WriteValue(writer, DefaultValue!.Value, ValueSize);
        }
        writer.UInt16((ushort)NextParameter).Byte((byte)((IsAdvanced == true ? 0x01 : 0) | (NoBulkSupport == true ? 0x02 : 0)));
    }

    internal static ConfigurationPropertiesReport Parse(CcFrame frame, CcContext context)
    {
        var payload = frame.Payload.Span;
        var r = frame.Reader();
        var parameter = r.ReadUInt16();
        var options1 = r.ReadByte();
        var format = (ConfigValueFormat)((options1 & 0x38) >> 3);
        var size = options1 & 0x07;
        // A value size of 0 is used to indicate unassigned parameters
        if (size != 0 && size is not (1 or 2 or 4)) throw new ArgumentException($"Invalid value size {size}");

        // GH#1309 Some devices don't tell us the first parameter if we query #0
        if (size == 0 && payload.Length < 5) return new ConfigurationPropertiesReport(parameter, 0, format, 0, raw: true);

        long? min = null, max = null, def = null;
        if (size > 0)
        {
            var minBytes = r.ReadBytes(size);
            var maxBytes = r.ReadBytes(size);
            var defBytes = r.ReadBytes(size);
            min = format == ConfigValueFormat.BitField ? 0 : ParseFormatted(minBytes, size, format);
            max = ParseFormatted(maxBytes, size, format);
            def = ParseFormatted(defBytes, size, format);
        }
        var next = r.ReadUInt16();

        bool? alters = null, readOnly = null, advanced = null, noBulk = null;
        if (r.TryReadByte() is { } options2)
        {
            // V4 adds an options byte after the next parameter and two bits in byte 2
            alters = (options1 & 0x80) != 0;
            readOnly = (options1 & 0x40) != 0;
            advanced = (options2 & 0x01) != 0;
            noBulk = (options2 & 0x02) != 0;
        }
        return new ConfigurationPropertiesReport(parameter, size, format, next, raw: true)
        {
            MinValue = min,
            MaxValue = max,
            DefaultValue = def,
            AltersCapabilities = alters,
            IsReadonly = readOnly,
            IsAdvanced = advanced,
            NoBulkSupport = noBulk,
        };
    }

    // zwave-js parseValue yields undefined for formats it does not know (4–7)
    private static long? ParseFormatted(ReadOnlySpan<byte> data, int size, ConfigValueFormat format) => format switch
    {
        ConfigValueFormat.SignedInteger => ConfigurationCc.ReadValue(data, size, ConfigValueFormat.SignedInteger),
        ConfigValueFormat.UnsignedInteger or ConfigValueFormat.Enumerated or ConfigValueFormat.BitField =>
            ConfigurationCc.ReadValue(data, size, ConfigValueFormat.UnsignedInteger),
        _ => null,
    };
}
