using System.Text;
using System.Text.RegularExpressions;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Security;

/// <summary>
/// Finds the network keys in a text that people have: the file of another program, a page they copied, or their own notes. The name of a
/// key can be before or after it, on the same line or on the next one, as in the Z-Wave PC Controller, zwave-js-ui and Home Assistant.
/// </summary>
public static partial class ZWaveKeyText
{
    /// <summary>The keys by the names of <see cref="Library.ZWaveKeyStore"/>, with what each is called for people.</summary>
    public static IReadOnlyDictionary<string, string> Names { get; } = new Dictionary<string, string>
    {
        ["S2AccessControl"] = "S2 Access Control", ["S2Authenticated"] = "S2 Authenticated", ["S2Unauthenticated"] = "S2 Unauthenticated", ["S0Legacy"] = "S0 Legacy",
        ["LongRangeS2AccessControl"] = "Long Range S2 Access Control", ["LongRangeS2Authenticated"] = "Long Range S2 Authenticated",
    };

    /// <summary>Reads the keys. No key is ever part of an error.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The keys that were found, by name; an error when there is none, or when it is not clear which is which.</returns>
    public static Result<IReadOnlyDictionary<string, byte[]>> Read(string text)
    {
        static Error Invalid(string message) => Error.Validation(DeviceProtocolsErrors.Invalid, message);
        List<(string? Name, byte[]? Key)> parts = [];
        var longRange = false;
        foreach (var line in (text ?? "").Split(['\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var keys = Hex().Matches(line);
            var rest = Hex().Replace(line, " \u0001 ");
            // Several on one line, as in JSON without line breaks: each piece of text belongs to the key after it.
            var pieces = rest.Split('\u0001');
            for (var i = 0; i < pieces.Length; i++)
            {
                var name = NameIn(pieces[i], ref longRange);
                if (name is not null) parts.Add((name, null));
                if (i < keys.Count) parts.Add((null, Convert.FromHexString(NotHex().Replace(Prefix().Replace(keys[i].Value, ""), ""))));
            }
        }
        var count = parts.Count(p => p.Key is not null);
        if (count == 0) return Invalid("There is no key in this text. A key has 32 characters, 0 to 9 and A to F.");
        if (parts.All(p => p.Name is null)) return Invalid("There are keys, but not which is which. Each needs its name next to it, e.g. \"S2 Access Control\".");

        // In some files the name comes first, in others the key. The first of them tells.
        var nameFirst = parts[0].Name is not null;
        var found = new Dictionary<string, byte[]>();
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].Key is not { } key) continue;
            var beside = nameFirst ? i - 1 : i + 1;
            if (beside < 0 || beside >= parts.Count || parts[beside].Name is not { } name) continue; // a key of something else
            if (found.TryGetValue(name, out var other) && !other.AsSpan().SequenceEqual(key)) return Invalid($"There are two different keys for {Names[name]}.");
            found[name] = key;
        }
        return found.Count == 0 ? Invalid("There are keys, but it is not clear which is which. Put the name of each in front of it.") : found;
    }

    private static string? NameIn(string text, ref bool longRange)
    {
        var plain = new StringBuilder();
        foreach (var c in text) if (char.IsLetterOrDigit(c)) plain.Append(char.ToLowerInvariant(c));
        var t = plain.ToString();
        if (t.Length == 0) return null;
        var isLongRange = t.Contains("longrange", StringComparison.Ordinal) || t.StartsWith("lrs2", StringComparison.Ordinal);
        var name = t.Contains("accesscontrol", StringComparison.Ordinal) ? "S2AccessControl" : t.Contains("unauthenticated", StringComparison.Ordinal) ? "S2Unauthenticated"
            : t.Contains("authenticated", StringComparison.Ordinal) ? "S2Authenticated" : t.Contains("s0", StringComparison.Ordinal) || t == "networkkey" ? "S0Legacy" : null;
        if (isLongRange) longRange = true; // a heading: it counts for what follows
        else if (name is "S0Legacy" or "S2Unauthenticated" || (name is null && (t.Contains("securitykeys", StringComparison.Ordinal) || t.Contains("s2keys", StringComparison.Ordinal)))) longRange = false;
        return name is "S2AccessControl" or "S2Authenticated" && longRange ? $"LongRange{name}" : name;
    }

    // 16 bytes, also as "0x01, 0x02, …" or "01-02-…"; not a part of something longer.
    [GeneratedRegex(@"(?<![0-9A-Fa-f])(?:(?:0x)?[0-9A-Fa-f]{2}[\s,:\-]*){15}(?:0x)?[0-9A-Fa-f]{2}(?![0-9A-Fa-f])")]
    private static partial Regex Hex();

    [GeneratedRegex("0[xX]")]
    private static partial Regex Prefix();

    [GeneratedRegex("[^0-9A-Fa-f]")]
    private static partial Regex NotHex();
}
