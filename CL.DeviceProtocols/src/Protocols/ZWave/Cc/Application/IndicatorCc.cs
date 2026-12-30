using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/IndicatorCC.ts (implemented version 4).

/// <summary>Indicator CC (0x87): LEDs, buzzers, backlights and "identify".</summary>
public static partial class IndicatorCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Supported Get (version 2).</summary>
    public const byte SupportedGet = 0x04;
    /// <summary>Supported Report (version 2).</summary>
    public const byte SupportedReport = 0x05;
    /// <summary>Description Get (version 4).</summary>
    public const byte DescriptionGet = 0x06;
    /// <summary>Description Report (version 4).</summary>
    public const byte DescriptionReport = 0x07;

    /// <summary>Most indicator objects in one command.</summary>
    public const int MaxIndicatorObjects = 31;

    /// <summary>The "Node Identify" indicator.</summary>
    public const byte NodeIdentify = 0x50;

    /// <summary>"supportedIndicatorIds" (internal).</summary>
    public static ValueId SupportedIndicatorIds(byte endpoint = 0) => new(CommandClasses.Indicator, endpoint, "supportedIndicatorIds");

    /// <summary>"value": the version 1 indicator value.</summary>
    public static ValueId ValueV1(byte endpoint = 0) => new(CommandClasses.Indicator, endpoint, "value");

    /// <summary>"identify" (version 3, write-only).</summary>
    public static ValueId Identify(byte endpoint = 0) => new(CommandClasses.Indicator, endpoint, "identify");

    /// <summary>"supportedPropertyIDs" of an indicator (internal).</summary>
    public static ValueId SupportedPropertyIds(int indicatorId, byte endpoint = 0) =>
        new(CommandClasses.Indicator, endpoint, "supportedPropertyIDs", Cch.Key(indicatorId));

    /// <summary>A version 2 indicator value: property is the indicator ID, key the property ID.</summary>
    public static ValueId ValueV2(int indicatorId, int propertyId, byte endpoint = 0) =>
        new(CommandClasses.Indicator, endpoint, Cch.Key(indicatorId), Cch.Key(propertyId));

    /// <summary>The timeout of an indicator (version 3), e.g. "1h2m3.5s".</summary>
    public static ValueId Timeout(int indicatorId, byte endpoint = 0) => new(CommandClasses.Indicator, endpoint, Cch.Key(indicatorId), "timeout");

    /// <summary>The description of a manufacturer-defined indicator (version 4, internal).</summary>
    public static ValueId IndicatorDescription(int indicatorId, byte endpoint = 0) => new(CommandClasses.Indicator, endpoint, Cch.Key(indicatorId));

    /// <summary>Metadata of "value".</summary>
    public static ValueMetadata ValueV1Metadata { get; } = ValueMetadata.Number("Indicator value", 0, 255);

    /// <summary>Metadata of "identify".</summary>
    public static ValueMetadata IdentifyMetadata { get; } = new()
    {
        Kind = ValueKind.Boolean,
        Readable = false,
        Writeable = true,
        Label = "Identify",
        States = new Dictionary<long, string> { [1] = "Identify" },
    };

    /// <summary>Whether an indicator ID is manufacturer-defined (0x80–0x9F).</summary>
    public static bool IsManufacturerDefined(int indicatorId) => indicatorId is >= 0x80 and <= 0x9F;

    /// <summary>The name of an indicator ID, "Default" for 0.</summary>
    public static string IndicatorName(int indicatorId) =>
        indicatorId == 0 ? "Default" : IndicatorTable.GetName(indicatorId) ?? $"unknown ({Group1Helpers.Hex(indicatorId)})";

    /// <summary>The label of an indicator value (zwave-js <c>getIndicatorLabel</c>).</summary>
    public static string IndicatorLabel(int indicatorId, int propertyId, string? overrideIndicatorLabel = null, string? overridePropertyLabel = null)
    {
        var defaultName = string.IsNullOrEmpty(overrideIndicatorLabel) ? IndicatorName(indicatorId) : overrideIndicatorLabel;
        var prop = IndicatorTable.GetProperty(propertyId);
        if (prop is null) return defaultName;
        if (indicatorId is >= 0x30 and <= 0x4E && (propertyId is 0x01 or 0x02 || !string.IsNullOrEmpty(overridePropertyLabel)))
        {
            var ret = IndicatorTable.GetName(indicatorId) ?? "";
            if (!string.IsNullOrEmpty(overridePropertyLabel)) ret += $" - {overridePropertyLabel}";
            return ret;
        }
        return $"{defaultName} - {(string.IsNullOrEmpty(overridePropertyLabel) ? prop.Label : overridePropertyLabel)}";
    }

    /// <summary>The metadata of an indicator value (zwave-js <c>getIndicatorMetadata</c>).</summary>
    public static ValueMetadata IndicatorMetadata(int indicatorId, int propertyId, string? overrideIndicatorLabel = null)
    {
        var label = IndicatorLabel(indicatorId, propertyId, overrideIndicatorLabel);
        var prop = IndicatorTable.GetProperty(propertyId);
        if (prop is null) return ValueMetadata.Number(label, 0, 255);
        if (prop.IsBoolean)
            return ValueMetadata.Boolean(label) with { Description = prop.Description, Readable = !prop.ReadOnly };
        // zwave-js spreads the property's min/max over UInt8, so unset bounds become unset.
        return ValueMetadata.Number(label, prop.Min, prop.Max) with { Description = prop.Description, Readable = !prop.ReadOnly };
    }

    /// <summary>Metadata of a timeout value.</summary>
    public static ValueMetadata TimeoutMetadata(int indicatorId, string? overrideIndicatorLabel = null) => new()
    {
        Kind = ValueKind.String,
        Writeable = true,
        Label = IndicatorLabel(indicatorId, 0x06, overrideIndicatorLabel, "Timeout"),
    };

    /// <summary>The objects that make a node identify itself (version 3).</summary>
    public static IReadOnlyList<IndicatorObject> IdentifyObjects { get; } =
    [
        new(NodeIdentify, 0x03, 0x08),
        new(NodeIdentify, 0x04, 0x03),
        new(NodeIdentify, 0x05, 0x06),
    ];

    [GeneratedRegex(@"^(?:(?<h>\d+)h)?(?:(?<m>\d+)m)?(?:(?<s>\d+(?:\.\d+)?)s)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TimeoutRegex();

    /// <summary>Parses a timeout string such as "1h", "5m30s" or "1.5s" (zwave-js <c>parseIndicatorTimeoutString</c>).</summary>
    public static IndicatorTimeout? ParseTimeout(string text)
    {
        if (text.Length == 0) return null;
        var match = TimeoutRegex().Match(text);
        if (!match.Success) return null;
        var h = match.Groups["h"];
        var m = match.Groups["m"];
        var s = match.Groups["s"];
        if (!h.Success && !m.Success && !s.Success) return null;
        return new IndicatorTimeout(
            h.Success ? Math.Clamp(int.Parse(h.Value, CultureInfo.InvariantCulture), 0, 255) : null,
            m.Success ? Math.Clamp(int.Parse(m.Value, CultureInfo.InvariantCulture), 0, 255) : null,
            s.Success ? Math.Clamp(Math.Round(double.Parse(s.Value, CultureInfo.InvariantCulture), 2), 0, 59.99) : null);
    }

    /// <summary>
    /// Builds the Set for a timeout (zwave-js <c>setTimeout</c>). With <paramref name="supportedPropertyIds"/> the
    /// timeout parts are checked against what the indicator supports, and an empty timeout resets all supported
    /// properties to 0; without it the check is skipped and an empty timeout resets the four timeout properties.
    /// </summary>
    public static IndicatorSet CreateTimeoutSet(int indicatorId, IndicatorTimeout? timeout, IReadOnlyList<int>? supportedPropertyIds = null)
    {
        var objects = new List<IndicatorObject>();
        if (timeout is not null)
        {
            var hours = timeout.Hours ?? 0;
            var minutes = timeout.Minutes ?? 0;
            var seconds = (int)Math.Floor(timeout.Seconds ?? 0);
            var hundredths = (int)Math.Round((timeout.Seconds ?? 0) % 1 * 100);
            void Add(int propertyId, int value, string unit)
            {
                if (value == 0) return;
                if (supportedPropertyIds is not null && !supportedPropertyIds.Contains(propertyId))
                    throw new ArgumentException($"The indicator {indicatorId} does not support setting the timeout in {unit}");
                objects.Add(new IndicatorObject((byte)indicatorId, (byte)propertyId, value));
            }
            Add(0x0A, hours, "hours");
            Add(0x06, minutes, "minutes");
            Add(0x07, seconds, "seconds");
            Add(0x08, hundredths, "1/100 seconds");
        }
        if (objects.Count == 0)
            foreach (var p in supportedPropertyIds ?? [0x0A, 0x06, 0x07, 0x08])
                objects.Add(new IndicatorObject((byte)indicatorId, (byte)p, 0));
        return new IndicatorSet(objects);
    }

    /// <summary>The timeout encoded in indicator objects (zwave-js <c>indicatorObjectsToTimeout</c>), or null.</summary>
    public static IndicatorTimeout? ObjectsToTimeout(IEnumerable<IndicatorObject> values)
    {
        var timeoutValues = values.Where(v => v.PropertyId is 0x0A or 0x06 or 0x07 or 0x08).ToList();
        if (timeoutValues.Count == 0) return null;
        int Find(int id) => timeoutValues.FirstOrDefault(v => v.PropertyId == id)?.NumericValue ?? 0;
        return new IndicatorTimeout(Find(0x0A), Find(0x06), Math.Clamp(Find(0x07), 0, 59) + Math.Clamp(Find(0x08), 0, 99) / 100.0);
    }

    /// <summary>Formats a timeout as zwave-js stores it, e.g. "1h30m2.5s".</summary>
    public static string FormatTimeout(IndicatorTimeout timeout)
    {
        var sb = new StringBuilder();
        if (timeout.Hours is > 0) sb.Append(CultureInfo.InvariantCulture, $"{timeout.Hours}h");
        if (timeout.Minutes is > 0) sb.Append(CultureInfo.InvariantCulture, $"{timeout.Minutes}m");
        if (timeout.Seconds is { } s && s != 0) sb.Append(s.ToString(CultureInfo.InvariantCulture)).Append('s');
        return sb.ToString();
    }

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Indicator, 4, new Dictionary<byte, CcParser>
    {
        [Set] = IndicatorSet.Parse,
        [Get] = IndicatorGet.Parse,
        [Report] = IndicatorReport.Parse,
        [SupportedGet] = IndicatorSupportedGet.Parse,
        [SupportedReport] = IndicatorSupportedReport.Parse,
        [DescriptionGet] = IndicatorDescriptionGet.Parse,
        [DescriptionReport] = IndicatorDescriptionReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = SetValueFor,
        PollValue = id => id.Property == "value" ? new IndicatorGet()
            : int.TryParse(id.Property, NumberStyles.Integer, CultureInfo.InvariantCulture, out var indicatorId) ? new IndicatorGet((byte)indicatorId)
            : null,
    };

    private static CommandClass? SetValueFor(ValueId id, object? value, ValueSetOptions options)
    {
        if (id.Property == "value") return new IndicatorSet(Group1Helpers.ToByte(value));
        if (id.Property == "identify")
        {
            Cch.ToBool(value);
            return new IndicatorSet(IdentifyObjects);
        }
        if (!int.TryParse(id.Property, NumberStyles.Integer, CultureInfo.InvariantCulture, out var indicatorId)) return null;
        if (id.PropertyKey == "timeout")
        {
            if (value is not string text) throw new ArgumentException($"Expected a string, got {value?.GetType().Name ?? "null"}.");
            IndicatorTimeout? timeout = null;
            if (text.Length > 0)
                timeout = ParseTimeout(text) ?? throw new ArgumentException($"The timeout string \"{text}\" is not valid");
            // Like zwave-js, only properties the indicator is known to support can be set.
            return CreateTimeoutSet(indicatorId, timeout, options.StoredValues is null
                ? null
                : Group1Helpers.IntList(options.Stored(SupportedPropertyIds(indicatorId, id.Endpoint))) ?? []);
        }
        if (id.KeyAsInt() is not { } propertyId) return null;
        var isBoolean = IndicatorTable.GetProperty(propertyId)?.IsBoolean == true;
        return new IndicatorSet([new IndicatorObject((byte)indicatorId, (byte)propertyId, isBoolean ? Cch.ToBool(value) : (int)Group1Helpers.ToByte(value))]);
    }

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            if (ctx.Version >= 3) ctx.SetMetadata(Identify(ctx.EndpointIndex), IdentifyMetadata);
            if (ctx.Version > 1)
            {
                ctx.Log("scanning supported indicator IDs...");
                var current = 0;
                var supportedIds = new List<int>();
                do
                {
                    var r = await ctx.GetAsync(new IndicatorSupportedGet((byte)current), ct).ConfigureAwait(false);
                    if (r.IsFailure)
                    {
                        ctx.Log("Time out while scanning supported indicator IDs, skipping interview...");
                        return r.Ok();
                    }
                    var report = r.Value!;
                    if (report.SupportedProperties.Count > 0) supportedIds.Add(current == 0 ? report.IndicatorId : current);
                    current = report.NextIndicatorId;
                } while (current != 0);
                ctx.SetValue(SupportedIndicatorIds(ctx.EndpointIndex), supportedIds);
                ctx.Log($"supported indicator IDs: {string.Join(", ", supportedIds)}");

                if (ctx.Version >= 4)
                {
                    var manufacturerDefined = supportedIds.Where(IsManufacturerDefined).ToList();
                    if (manufacturerDefined.Count > 0)
                    {
                        ctx.Log("retrieving description for manufacturer-defined indicator IDs...");
                        foreach (var id in manufacturerDefined)
                            await ctx.GetAsync(new IndicatorDescriptionGet((byte)id), ct).ConfigureAwait(false);
                    }
                }
            }
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            if (ctx.Version == 1)
            {
                ctx.Log("requesting current indicator value...");
                await ctx.GetAsync(new IndicatorGet(), ct).ConfigureAwait(false);
                return Result.Success();
            }
            foreach (var id in Group1Helpers.IntList(ctx.GetValue(SupportedIndicatorIds(ctx.EndpointIndex))) ?? [])
            {
                ctx.Log($"requesting current indicator value (id = {Group1Helpers.Hex(id)})...");
                await ctx.GetAsync(new IndicatorGet((byte)id), ct).ConfigureAwait(false);
            }
            return Result.Success();
        }
    }
}

/// <summary>An indicator timeout; at least one part is set.</summary>
/// <param name="Hours">Whole hours (0–255).</param>
/// <param name="Minutes">Whole minutes (0–255).</param>
/// <param name="Seconds">Seconds with hundredths (0–59.99).</param>
public sealed record IndicatorTimeout(int? Hours = null, int? Minutes = null, double? Seconds = null);

/// <summary>One indicator property value (version 2).</summary>
/// <param name="IndicatorId">The indicator.</param>
/// <param name="PropertyId">The property.</param>
/// <param name="Value">A number (0–255) or a bool.</param>
public sealed record IndicatorObject(byte IndicatorId, byte PropertyId, object Value)
{
    /// <summary>The encoded byte: 0xFF for true, 0x00 for false, else the number.</summary>
    public byte Encoded => Value switch
    {
        true => 0xFF,
        false => 0x00,
        _ => (byte)Cch.ToInt(Value),
    };

    /// <summary>The value as a number (bools as 0xFF / 0).</summary>
    public int NumericValue => Encoded;
}

/// <summary>Common encoding of Indicator Set and Report.</summary>
internal static class IndicatorObjects
{
    public static void Write(PayloadWriter writer, byte? value, IReadOnlyList<IndicatorObject>? values)
    {
        if (values is null)
        {
            writer.Byte(value ?? 0);
            return;
        }
        var count = values.Count; // at most 31, checked by the constructors
        writer.Byte(0).Byte((byte)count);
        for (var i = 0; i < count; i++) writer.Byte(values[i].IndicatorId).Byte(values[i].PropertyId).Byte(values[i].Encoded);
    }

    public static (byte? Value, List<IndicatorObject>? Values) Read(CcFrame frame)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        var count = p.Length >= 2 ? p[1] & 0b11111 : 0;
        if (count == 0) return (p[0], null);
        if (p.Length < 2 + 3 * count) throw new PayloadTooShortException(2 + 3 * count, p.Length);
        var values = new List<IndicatorObject>();
        for (var i = 0; i < count; i++)
        {
            var o = 2 + 3 * i;
            values.Add(new IndicatorObject(p[o], p[o + 1], (int)p[o + 2]));
        }
        return (null, values);
    }
}

/// <summary>Sets the indicator.</summary>
public sealed class IndicatorSet : CommandClass
{
    /// <summary>Sets the version 1 indicator value.</summary>
    /// <param name="value">0 off, 1–99 level, 0xFF on.</param>
    public IndicatorSet(byte value) => Indicator0Value = value;

    /// <summary>Sets indicator properties (version 2).</summary>
    /// <param name="values">Up to 31 values.</param>
    /// <exception cref="ArgumentException">More than 31 values.</exception>
    public IndicatorSet(IReadOnlyList<IndicatorObject> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count > IndicatorCc.MaxIndicatorObjects)
            throw new ArgumentException($"Only {IndicatorCc.MaxIndicatorObjects} indicator values can be set at a time!");
        Values = values;
    }

    /// <summary>The version 1 value.</summary>
    public byte? Indicator0Value { get; }

    /// <summary>The version 2 values.</summary>
    public IReadOnlyList<IndicatorObject>? Values { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Indicator;

    /// <inheritdoc/>
    public override byte Command => IndicatorCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => IndicatorObjects.Write(writer, Indicator0Value, Values);

    internal static IndicatorSet Parse(CcFrame frame, CcContext context)
    {
        var (value, values) = IndicatorObjects.Read(frame);
        return values is null ? new IndicatorSet(value!.Value) : new IndicatorSet(values);
    }
}

/// <summary>Asks for an indicator.</summary>
/// <param name="indicatorId">The indicator (version 2); null for the version 1 value.</param>
public sealed class IndicatorGet(byte? indicatorId = null) : CcGet<IndicatorReport>
{
    /// <summary>The indicator.</summary>
    public byte? IndicatorId => indicatorId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Indicator;

    /// <inheritdoc/>
    public override byte Command => IndicatorCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        if (indicatorId is { } id) writer.Byte(id);
    }

    internal static IndicatorGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().TryReadByte());
}

/// <summary>The state of an indicator.</summary>
public sealed class IndicatorReport : CommandClass
{
    private byte _version = 4;

    /// <summary>A version 1 report.</summary>
    /// <param name="value">The indicator value.</param>
    public IndicatorReport(byte value) => Indicator0Value = value;

    /// <summary>A version 2 report.</summary>
    /// <param name="values">Up to 31 values.</param>
    public IndicatorReport(IReadOnlyList<IndicatorObject> values)
    {
        if (values.Count > IndicatorCc.MaxIndicatorObjects)
            throw new ArgumentException($"Only {IndicatorCc.MaxIndicatorObjects} indicator values can be set at a time!");
        Values = values;
    }

    /// <summary>The version 1 value.</summary>
    public byte? Indicator0Value { get; }

    /// <summary>The version 2 values (as received; booleans are converted in <see cref="GetValues()"/>).</summary>
    public IReadOnlyList<IndicatorObject>? Values { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Indicator;

    /// <inheritdoc/>
    public override byte Command => IndicatorCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => IndicatorObjects.Write(writer, Indicator0Value, Values);

    /// <inheritdoc/>
    /// <remarks>Without stored values nothing is filtered by the supported property IDs.</remarks>
    public override IEnumerable<ValueUpdate> GetValues() => GetValues(_ => null, onlySupported: false);

    /// <summary>
    /// The values, with access to stored values (zwave-js <c>persistValues</c>): a version 1 value is ignored when the
    /// node supports version 2 indicators; version 2 values are only stored for property IDs the indicator is known to
    /// support; manufacturer-defined indicators use their stored description as label.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        ArgumentNullException.ThrowIfNull(storedValue);
        return GetValues(storedValue, onlySupported: true);
    }

    private IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue, bool onlySupported)
    {
        if (Indicator0Value is { } v1)
        {
            if (!SupportsV2Indicators(storedValue))
                yield return new ValueUpdate(IndicatorCc.ValueV1(EndpointIndex), (int)v1, IndicatorCc.ValueV1Metadata);
            yield break;
        }
        if (Values is null || _version < 2) yield break;

        foreach (var value in Values)
        {
            var overrideLabel = OverrideLabel(storedValue, value.IndicatorId);
            var metadata = IndicatorCc.IndicatorMetadata(value.IndicatorId, value.PropertyId, overrideLabel);
            if (value.IndicatorId == IndicatorCc.NodeIdentify) continue;
            if (IndicatorTable.GetProperty(value.PropertyId) is not { ExposeAsValue: true }) continue;
            if (!IsSupported(value)) continue;
            object converted = metadata.Kind == ValueKind.Boolean ? value.NumericValue != 0 : value.NumericValue;
            yield return new ValueUpdate(IndicatorCc.ValueV2(value.IndicatorId, value.PropertyId, EndpointIndex), converted, metadata);
        }

        if (_version < 3) yield break;
        foreach (var group in Values.GroupBy(v => v.IndicatorId))
        {
            if (IndicatorCc.ObjectsToTimeout(group.Where(IsSupported)) is not { } timeout) continue;
            yield return new ValueUpdate(IndicatorCc.Timeout(group.Key, EndpointIndex), IndicatorCc.FormatTimeout(timeout),
                IndicatorCc.TimeoutMetadata(group.Key, OverrideLabel(storedValue, group.Key)));
        }

        // Some devices report every property they know in every report, also ones the indicator does not have.
        bool IsSupported(IndicatorObject o) => !onlySupported
            || Group1Helpers.IntList(storedValue(IndicatorCc.SupportedPropertyIds(o.IndicatorId, EndpointIndex)))?.Contains(o.PropertyId) == true;
    }

    private bool SupportsV2Indicators(Func<ValueId, object?> storedValue)
    {
        var ids = Group1Helpers.IntList(storedValue(IndicatorCc.SupportedIndicatorIds(EndpointIndex)));
        if (ids is not { Count: > 0 }) return false;
        return ids.Any(id => Group1Helpers.IntList(storedValue(IndicatorCc.SupportedPropertyIds(id, EndpointIndex))) is { Count: > 0 });
    }

    private string? OverrideLabel(Func<ValueId, object?> storedValue, int indicatorId) =>
        IndicatorCc.IsManufacturerDefined(indicatorId) ? storedValue(IndicatorCc.IndicatorDescription(indicatorId, EndpointIndex)) as string : null;

    internal static IndicatorReport Parse(CcFrame frame, CcContext context)
    {
        var (value, values) = IndicatorObjects.Read(frame);
        var report = values is null ? new IndicatorReport(value!.Value) : new IndicatorReport(values);
        report._version = Group1Helpers.EffectiveVersion(context, frame, 4);
        return report;
    }
}

/// <summary>Asks for the properties of an indicator (version 2); 0 asks for the first supported one.</summary>
/// <param name="indicatorId">The indicator.</param>
public sealed class IndicatorSupportedGet(byte indicatorId) : CcGet<IndicatorSupportedReport>
{
    /// <summary>The indicator.</summary>
    public byte IndicatorId => indicatorId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Indicator;

    /// <inheritdoc/>
    public override byte Command => IndicatorCc.SupportedGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(indicatorId);

    /// <inheritdoc/>
    protected override bool Matches(IndicatorSupportedReport report) => indicatorId == 0 || report.IndicatorId == indicatorId;

    internal static IndicatorSupportedGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>The properties of an indicator and the next supported one (version 2).</summary>
/// <param name="indicatorId">The indicator.</param>
/// <param name="nextIndicatorId">The next supported indicator; 0 for none.</param>
/// <param name="supportedProperties">The property IDs.</param>
public sealed class IndicatorSupportedReport(byte indicatorId, byte nextIndicatorId, IReadOnlyList<int> supportedProperties) : CommandClass
{
    /// <summary>The indicator.</summary>
    public byte IndicatorId => indicatorId;

    /// <summary>The next indicator.</summary>
    public byte NextIndicatorId => nextIndicatorId;

    /// <summary>The property IDs.</summary>
    public IReadOnlyList<int> SupportedProperties => supportedProperties;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Indicator;

    /// <inheritdoc/>
    public override byte Command => IndicatorCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var mask = supportedProperties.Count > 0 ? BitMask.Encode(supportedProperties, supportedProperties.Max(), 0) : [];
        writer.Byte(indicatorId).Byte(nextIndicatorId).Byte((byte)mask.Length).Bytes(mask);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (indicatorId != 0)
            yield return new ValueUpdate(IndicatorCc.SupportedPropertyIds(indicatorId, EndpointIndex), supportedProperties);
    }

    internal static IndicatorSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 3) throw new PayloadTooShortException(3, p.Length);
        var length = p[2] & 0b11111;
        List<int> properties = [];
        if (length > 0)
        {
            if (p.Length < 3 + length) throw new PayloadTooShortException(3 + length, p.Length);
            properties = [.. BitMask.Parse(p.Slice(3, length), 0).Where(v => v != 0)];
        }
        return new IndicatorSupportedReport(p[0], p[1], properties);
    }
}

/// <summary>Asks for the description of a manufacturer-defined indicator (version 4).</summary>
/// <param name="indicatorId">The indicator.</param>
public sealed class IndicatorDescriptionGet(byte indicatorId) : CcGet<IndicatorDescriptionReport>
{
    /// <summary>The indicator.</summary>
    public byte IndicatorId => indicatorId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Indicator;

    /// <inheritdoc/>
    public override byte Command => IndicatorCc.DescriptionGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(indicatorId);

    /// <inheritdoc/>
    protected override bool Matches(IndicatorDescriptionReport report) => report.IndicatorId == indicatorId;

    internal static IndicatorDescriptionGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>The description of a manufacturer-defined indicator (version 4).</summary>
/// <param name="indicatorId">The indicator.</param>
/// <param name="description">The description.</param>
public sealed class IndicatorDescriptionReport(byte indicatorId, string description) : CommandClass
{
    private byte _version = 4;

    /// <summary>The indicator.</summary>
    public byte IndicatorId => indicatorId;

    /// <summary>The description.</summary>
    public string Description => description;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Indicator;

    /// <inheritdoc/>
    public override byte Command => IndicatorCc.DescriptionReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var bytes = Encoding.UTF8.GetBytes(description);
        writer.Byte(indicatorId).Byte((byte)bytes.Length).Bytes(bytes);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (description.Length > 0 && _version >= 4)
            yield return new ValueUpdate(IndicatorCc.IndicatorDescription(indicatorId, EndpointIndex), description);
    }

    internal static IndicatorDescriptionReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var id = r.ReadByte();
        var length = r.ReadByte();
        var text = Group1Helpers.StripControlCharacters(Encoding.UTF8.GetString(r.ReadBytes(length)), keepNewlines: true);
        return new IndicatorDescriptionReport(id, text) { _version = Group1Helpers.EffectiveVersion(context, frame, 4) };
    }
}
