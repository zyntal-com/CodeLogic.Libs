using System.Globalization;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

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
            foreach (var k in only) ret[k] = Name(names, k); // a reported value without a name stays selectable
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

    /// <summary>
    /// The value given to a setter as a member of a name table; throws <see cref="ArgumentException"/> for anything else
    /// (zwave-js <c>validateArgs({ strictEnums: true })</c>), so it is never cut down to the bits of the field.
    /// </summary>
    public static byte Member(IReadOnlyDictionary<int, string> names, object? value, string what)
    {
        var n = Cch.ToNumber(value);
        if (n != Math.Floor(n) || n is < 0 or > 255 || !names.ContainsKey((int)n))
            throw new ArgumentException($"{n.ToString(CultureInfo.InvariantCulture)} is not a valid {what}.");
        return (byte)n;
    }

    /// <summary>The value given to a setter as a whole number of a range; throws <see cref="ArgumentException"/> outside it.</summary>
    public static int InRange(object? value, int min, int max, string what)
    {
        var n = Math.Round(Cch.ToNumber(value));
        if (!(n >= min && n <= max)) throw new ArgumentException($"{what} must be between {min} and {max}.");
        return (int)n;
    }

    /// <summary>A stored value of the node a setter is building a command for, or null.</summary>
    public static object? Stored(ValueSetOptions options, ValueId id) =>
        options.StoredValues is { } values && values.TryGetValue(id, out var v) ? v : null;

    /// <summary>A stored number, or null.</summary>
    public static double? Number(object? stored) => stored is null or bool or string or not IConvertible ? null : Cch.ToNumber(stored);

    /// <summary>A stored list of numbers (supported modes, types or scales), or null.</summary>
    public static IReadOnlyList<int>? Numbers(object? stored) => stored as IReadOnlyList<int>;

    /// <summary>The numbers of the bits that are set, from bit 0 of the first byte.</summary>
    public static IReadOnlyList<int> FromBitMask(ReadOnlySpan<byte> mask)
    {
        var ret = new List<int>();
        for (var i = 0; i < mask.Length * 8; i++)
            if ((mask[i / 8] & (1 << (i % 8))) != 0) ret.Add(i);
        return ret;
    }

    /// <summary>The shortest bit mask with these bits set.</summary>
    public static byte[] ToBitMask(IReadOnlyList<int> bits)
    {
        var mask = new byte[bits.Count == 0 ? 0 : bits.Max() / 8 + 1];
        foreach (var bit in bits) mask[bit / 8] |= (byte)(1 << (bit % 8));
        return mask;
    }

    /// <summary>A copy of a list of ints as a read-only list.</summary>
    public static IReadOnlyList<int> List(IEnumerable<int> values) => [.. values];
}
