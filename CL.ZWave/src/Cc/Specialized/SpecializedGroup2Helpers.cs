using System.Globalization;

namespace CL.ZWave.Cc.Specialized;

// Helpers shared by the CCs of this folder (zwave-js enumValuesToMetadataStates, named scales and hex arguments).
internal static class Sg2
{
    /// <summary>Metadata states from a name table, optionally restricted to <paramref name="only"/> (zwave-js enumValuesToMetadataStates).</summary>
    public static IReadOnlyDictionary<long, string> States(IReadOnlyDictionary<int, string> names, IEnumerable<int>? only = null)
    {
        var ret = new Dictionary<long, string>();
        if (only is null)
        {
            foreach (var (k, v) in names) ret[k] = v;
        }
        else
        {
            foreach (var k in only)
                if (names.TryGetValue(k, out var v)) ret[k] = v;
        }
        return ret;
    }

    /// <summary>The name of a value, or "unknown (0x..)" like zwave-js getEnumMemberName.</summary>
    public static string Name(IReadOnlyDictionary<int, string> names, int value) =>
        names.TryGetValue(value, out var n) ? n : $"unknown ({Hex(value)})";

    /// <summary>Formats like zwave-js num2hex.</summary>
    public static string Hex(int value) => "0x" + value.ToString(value > 0xFF ? "x4" : "x2", CultureInfo.InvariantCulture);

    /// <summary>A named scale (zwave-js getNamedScale ?? getUnknownScale): label and unit.</summary>
    public static (string Label, string? Unit) Scale(IReadOnlyDictionary<int, (string Label, string Unit)> group, int key) =>
        group.TryGetValue(key, out var s) ? (s.Label, s.Unit) : ($"Unknown ({Hex(key)})", null);

    /// <summary>zwave-js named scale group "temperature".</summary>
    public static readonly IReadOnlyDictionary<int, (string Label, string Unit)> TemperatureScales = new Dictionary<int, (string, string)>
    {
        [0x00] = ("Celsius", "°C"),
        [0x01] = ("Fahrenheit", "°F"),
    };

    /// <summary>zwave-js named scale group "humidity".</summary>
    public static readonly IReadOnlyDictionary<int, (string Label, string Unit)> HumidityScales = new Dictionary<int, (string, string)>
    {
        [0x00] = ("Percentage value", "%"),
        [0x01] = ("Absolute humidity", "g/m³"),
    };

    /// <summary>Bytes from a byte array or an even-length hex string; throws <see cref="ArgumentException"/> otherwise.</summary>
    public static byte[] ToBytes(object? value) => value switch
    {
        byte[] b => b,
        ReadOnlyMemory<byte> m => m.ToArray(),
        string s when s.Length % 2 == 0 && s.All(Uri.IsHexDigit) => Convert.FromHexString(s),
        string => throw new ArgumentException("Manufacturer data must be represented as hexadecimal when passed as a string!"),
        _ => throw new ArgumentException($"Expected bytes, got {value?.GetType().Name ?? "null"}."),
    };

    /// <summary>A copy of a list of ints as a read-only list.</summary>
    public static IReadOnlyList<int> List(IEnumerable<int> values) => [.. values];
}
