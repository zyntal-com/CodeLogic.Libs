using System.Globalization;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js core/src/registries (Scales.ts, Sensors.ts, Meters.ts, Indicators.ts).
// The data itself lives in the generated *.g.cs files next to this one.

/// <summary>A scale of a Multilevel Sensor type.</summary>
/// <param name="Key">The scale number.</param>
/// <param name="Label">A label.</param>
/// <param name="Unit">The unit, when the scale has one.</param>
/// <param name="Description">A description, when the spec gives one.</param>
public sealed record SensorScale(int Key, string Label, string? Unit = null, string? Description = null)
{
    /// <summary>A scale that is not in the table (zwave-js <c>getUnknownScale</c>).</summary>
    public static SensorScale Unknown(int key) => new(key, $"Unknown ({Group1Helpers.Hex(key)})");
}

/// <summary>A Multilevel Sensor type with its scales.</summary>
/// <param name="Key">The sensor type.</param>
/// <param name="Label">A label, also the value property name.</param>
/// <param name="ScaleGroupName">The named scale group the type shares, if any (e.g. "temperature").</param>
/// <param name="Scales">The scales by number.</param>
public sealed record MultilevelSensorType(int Key, string Label, string? ScaleGroupName, IReadOnlyDictionary<int, SensorScale> Scales);

/// <summary>The Multilevel Sensor types and scales of the Z-Wave specification.</summary>
public static partial class MultilevelSensorTypes
{
    private static readonly Dictionary<int, MultilevelSensorType> Table = Build();

    /// <summary>All sensor types.</summary>
    public static IReadOnlyDictionary<int, MultilevelSensorType> All => Table;

    /// <summary>A sensor type, or null when unknown.</summary>
    public static MultilevelSensorType? Get(int type) => Table.GetValueOrDefault(type);

    /// <summary>The name of a sensor type, or <c>UNKNOWN (0xNN)</c>.</summary>
    public static string GetName(int type) => Get(type)?.Label ?? $"UNKNOWN ({Group1Helpers.Hex(type)})";

    /// <summary>A scale of a sensor type, or null when unknown.</summary>
    public static SensorScale? GetScale(int type, int scale) => Get(type)?.Scales.GetValueOrDefault(scale);

    /// <summary>The sensor type whose name (label) is <paramref name="name"/>, or null.</summary>
    public static MultilevelSensorType? FindByName(string name)
    {
        foreach (var t in Table.Values)
            if (t.Label == name) return t;
        return null;
    }
}

/// <summary>A scale of a meter type.</summary>
/// <param name="Key">The scale number.</param>
/// <param name="Label">A label.</param>
/// <param name="Unit">The unit, when the scale has one.</param>
public sealed record MeterScale(int Key, string Label, string? Unit = null)
{
    /// <summary>A scale that is not in the table (zwave-js <c>getUnknownMeterScale</c>).</summary>
    public static MeterScale Unknown(int key) => new(key, $"Unknown ({Group1Helpers.Hex(key)})");
}

/// <summary>A meter type with its scales.</summary>
/// <param name="Key">The meter type.</param>
/// <param name="Name">The name.</param>
/// <param name="Scales">The scales by number.</param>
public sealed record MeterType(int Key, string Name, IReadOnlyDictionary<int, MeterScale> Scales);

/// <summary>The meter types and scales of the Z-Wave specification.</summary>
public static partial class MeterTypes
{
    private static readonly Dictionary<int, MeterType> Table = Build();

    /// <summary>All meter types.</summary>
    public static IReadOnlyDictionary<int, MeterType> All => Table;

    /// <summary>A meter type, or null when unknown.</summary>
    public static MeterType? Get(int type) => Table.GetValueOrDefault(type);

    /// <summary>The name of a meter type, or <c>UNKNOWN (0xNN)</c>.</summary>
    public static string GetName(int type) => Get(type)?.Name ?? $"UNKNOWN ({Group1Helpers.Hex(type)})";

    /// <summary>A scale of a meter type, or null when unknown.</summary>
    public static MeterScale? GetScale(int type, int scale) => Get(type)?.Scales.GetValueOrDefault(scale);
}

/// <summary>A property of an indicator (Indicator CC v2+).</summary>
/// <param name="Id">The property ID.</param>
/// <param name="Label">A label.</param>
/// <param name="Description">A description.</param>
/// <param name="Min">Lowest value, when restricted.</param>
/// <param name="Max">Highest value, when restricted.</param>
/// <param name="ReadOnly">Whether the property can only be read.</param>
/// <param name="IsBoolean">Whether the value is a boolean (otherwise a number).</param>
/// <param name="ExposeAsValue">Whether the property is exposed as a CC value.</param>
public sealed record IndicatorPropertyInfo(int Id, string Label, string? Description, double? Min, double? Max, bool ReadOnly, bool IsBoolean,
    bool ExposeAsValue);

/// <summary>The indicator IDs and indicator properties of the Z-Wave specification.</summary>
public static partial class IndicatorTable
{
    private static readonly Dictionary<int, string> Names = BuildNames();
    private static readonly Dictionary<int, IndicatorPropertyInfo> Properties = BuildProperties();

    /// <summary>All indicator IDs with their names.</summary>
    public static IReadOnlyDictionary<int, string> Indicators => Names;

    /// <summary>All indicator properties.</summary>
    public static IReadOnlyDictionary<int, IndicatorPropertyInfo> AllProperties => Properties;

    /// <summary>The name of an indicator ID, or null when unknown.</summary>
    public static string? GetName(int indicatorId) => Names.GetValueOrDefault(indicatorId);

    /// <summary>An indicator property, or null when unknown.</summary>
    public static IndicatorPropertyInfo? GetProperty(int propertyId) => Properties.GetValueOrDefault(propertyId);
}

/// <summary>Formatting shared by the spec tables.</summary>
internal static class Group1Helpers
{
    /// <summary>zwave-js <c>num2hex</c>: <c>0x</c> and at least two lowercase hex digits.</summary>
    public static string Hex(int value) => "0x" + value.ToString("x2", CultureInfo.InvariantCulture);

    /// <summary>
    /// A value given to a setter as a byte. Throws <see cref="ArgumentException"/> below <paramref name="min"/> or above
    /// 255, so a wrong number is reported instead of wrapping around to another one.
    /// </summary>
    public static byte ToByte(object? value, int min = 0)
    {
        var number = Cch.ToInt(value);
        return number >= min && number <= byte.MaxValue
            ? (byte)number
            : throw new ArgumentException($"The value {number} must be between {min} and {byte.MaxValue}.");
    }

    /// <summary>A stored value of the node a setter is building a command for (null: none, or not known).</summary>
    public static object? Stored(this ValueSetOptions options, ValueId id) => options.StoredValues?.GetValueOrDefault(id);

    /// <summary>A list value as stored in the value DB, read back as ints (null when missing or not a list).</summary>
    public static IReadOnlyList<int>? IntList(object? value)
    {
        if (value is IReadOnlyList<int> list) return list;
        if (value is not System.Collections.IEnumerable items || value is string) return null;
        var ret = new List<int>();
        foreach (var item in items) ret.Add(Cch.ToInt(item));
        return ret;
    }

    /// <summary>
    /// zwave-js <c>Duration.from</c>: a <see cref="Duration"/>, or a string such as <c>"default"</c>, <c>"1m17s"</c> or
    /// <c>"2h"</c>. Null when the input is null, empty or invalid.
    /// </summary>
    public static Duration? DurationFrom(object? value)
    {
        if (value is Duration d) return d;
        if (value is not string text || text.Length == 0) return null;
        if (text == "default") return Duration.Default;
        var match = System.Text.RegularExpressions.Regex.Match(text, @"^(?:(?<h>\d+)h)?(?:(?<m>\d+)m)?(?:(?<s>\d+)s)?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        static int Part(System.Text.RegularExpressions.Group g) =>
            g.Success ? int.Parse(g.Value, CultureInfo.InvariantCulture) : 0;
        var hours = Part(match.Groups["h"]);
        var minutes = Part(match.Groups["m"]);
        var seconds = Part(match.Groups["s"]);
        if (hours != 0 || minutes * 60 + seconds > 127)
        {
            var totalMinutes = 60 * hours + minutes + (int)Math.Round(seconds / 60.0, MidpointRounding.AwayFromZero);
            return totalMinutes <= 127 ? Duration.FromTime(TimeSpan.FromMinutes(totalMinutes)) : null;
        }
        return Duration.FromTime(TimeSpan.FromSeconds(minutes * 60 + seconds));
    }

    /// <summary>A stored duration that may be sent in a Set: null when there is none or it is unknown (Set cannot carry that).</summary>
    public static Duration? SettableDuration(object? stored) => DurationFrom(stored) is { Kind: not DurationKind.Unknown } d ? d : null;

    /// <summary>Encodes a duration for a report (zwave-js <c>serializeReport</c>): unknown is 0xFE, default 0x00.</summary>
    public static byte EncodeReport(Duration duration) => duration.Kind switch
    {
        DurationKind.Unknown => 0xFE,
        DurationKind.Default => 0x00,
        _ => duration.Encode(),
    };

    /// <summary>zwave-js <c>stripControlCharacters</c>: cuts at the first NUL and removes control and bidi characters.</summary>
    public static string StripControlCharacters(string text, bool keepNewlines = false)
    {
        var nul = text.IndexOf('\0', StringComparison.Ordinal);
        if (nul >= 0) text = text[..nul];
        if (keepNewlines) text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            var strip = c is <= '\u001f' or (>= '\u007f' and <= '\u009f') or '\u061c' or '\u200e' or '\u200f' or '\u2028' or '\u2029'
                or (>= '\u202a' and <= '\u202e') or (>= '\u2066' and <= '\u2069');
            if (strip && !(keepNewlines && c == '\n')) continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>The version to interpret an incoming command with (zwave-js <c>getEffectiveCCVersion</c>: unknown → implemented).</summary>
    public static byte EffectiveVersion(CcContext context, CcFrame frame, byte implemented)
    {
        var v = context.GetSupportedVersion(frame.NodeId, frame.EndpointIndex, frame.CommandClass);
        return v == 0 ? implemented : v;
    }
}
