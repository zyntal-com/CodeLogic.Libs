using System.Buffers.Text;
using System.Globalization;
using System.Text;
using CL.Data.Errors;
using CodeLogic.Core.Results;

namespace CL.Data.Query;

/// <summary>A page of a keyset (cursor) paged query.</summary>
/// <typeparam name="T">Row type.</typeparam>
/// <param name="Items">Rows on this page.</param>
/// <param name="NextCursor">Pass to <c>ToCursorPageAsync(size, after)</c> for the next page; null on the last page.</param>
public sealed record CursorPage<T>(IReadOnlyList<T> Items, string? NextCursor)
{
    /// <summary>True when there is a next page.</summary>
    public bool HasMore => NextCursor is not null;

    /// <summary>
    /// Pass to <c>ToCursorPageBeforeAsync(size, before)</c> for the page in front of this one. Null on a first page
    /// (one read without a cursor) and when a backward read found nothing further in front.
    /// </summary>
    public string? PreviousCursor { get; init; }

    /// <summary>True when there may be a page in front of this one.</summary>
    public bool HasPrevious => PreviousCursor is not null;
}

/// <summary>
/// Opaque cursor: the sort values of the last row plus a fingerprint of the query's ordering, base64url-encoded.
/// A cursor from a differently ordered query is rejected with <c>data.invalid_cursor</c>.
/// </summary>
internal static class CursorToken
{
    private const char Separator = '\u001f';

    private const int MacLength = 16;   // HMAC-SHA256 truncated to 128 bits

    /// <param name="fingerprint">The query's ordering.</param>
    /// <param name="values">The sort values of the row.</param>
    /// <param name="key">Signing key, or null for an unsigned cursor.</param>
    /// <param name="scope">What the cursor is bound to besides the ordering (the tenant); part of the signature only.</param>
    public static string Encode(string fingerprint, IReadOnlyList<object?> values, byte[]? key = null, string? scope = null)
    {
        var sb = new StringBuilder(fingerprint);
        foreach (var value in values) sb.Append(Separator).Append(EncodeValue(value));
        var payload = Encoding.UTF8.GetBytes(sb.ToString());
        var token = Base64Url.EncodeToString(payload);
        return key is null ? token : token + "." + Base64Url.EncodeToString(Mac(payload, key, scope));
    }

    private static byte[] Mac(byte[] payload, byte[] key, string? scope)
    {
        var scoped = Encoding.UTF8.GetBytes(scope ?? "");
        var input = new byte[payload.Length + 1 + scoped.Length];
        payload.CopyTo(input, 0);
        input[payload.Length] = 0x1f;
        scoped.CopyTo(input, payload.Length + 1);
        return System.Security.Cryptography.HMACSHA256.HashData(key, input)[..MacLength];
    }

    public static Result<object?[]> Decode(string token, string fingerprint, IReadOnlyList<Type> types, byte[]? key = null, string? scope = null)
    {
        string text;
        try
        {
            var dot = token.IndexOf('.');
            // With a key every cursor must carry a valid signature; without one a signed cursor is just read.
            if (key is not null && dot < 0) return DataErrors.InvalidCursor("The cursor is not valid.");
            var payload = Base64Url.DecodeFromChars(dot < 0 ? token : token.AsSpan(0, dot));
            if (key is not null)
            {
                var mac = Base64Url.DecodeFromChars(token.AsSpan(dot + 1));
                if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(mac, Mac(payload, key, scope)))
                    return DataErrors.InvalidCursor("The cursor is not valid.");
            }
            text = Encoding.UTF8.GetString(payload);
        }
        catch (FormatException)
        {
            return DataErrors.InvalidCursor("The cursor is not valid.");
        }

        var parts = text.Split(Separator);
        if (parts[0] != fingerprint || parts.Length - 1 != types.Count)
            return DataErrors.InvalidCursor("The cursor belongs to a query with a different order.");

        var values = new object?[types.Count];
        for (var i = 0; i < types.Count; i++)
        {
            if (DecodeValue(parts[i + 1], Nullable.GetUnderlyingType(types[i]) ?? types[i]) is not { } decoded)
                return DataErrors.InvalidCursor("The cursor is not valid.");
            values[i] = decoded.Value;
        }
        return values;
    }

    private static string EncodeValue(object? value) => value switch
    {
        null => "n",
        // Text that holds the separator travels encoded, so it cannot be taken for the end of the value.
        string s => s.Contains(Separator) ? "e" + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(s)) : "s" + s,
        bool b => b ? "b1" : "b0",
        // Binary keys (rowversion, hashes) travel as base64; the default case would send "System.Byte[]".
        byte[] bytes => "x" + Base64Url.EncodeToString(bytes),
        char c => "c" + ((int)c).ToString(CultureInfo.InvariantCulture),
        Guid g => "g" + g.ToString("N"),
        DateTimeOffset dto => "t" + dto.UtcTicks.ToString(CultureInfo.InvariantCulture),
        DateTime dt => "t" + (dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt).Ticks.ToString(CultureInfo.InvariantCulture),
        Enum e when Enum.GetUnderlyingType(e.GetType()) == typeof(ulong) => "u" + Convert.ToUInt64(e, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        Enum e => "i" + Convert.ToInt64(e, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        // Convert.ChangeType cannot read these back from text.
        DateOnly d => "d" + d.DayNumber.ToString(CultureInfo.InvariantCulture),
        TimeOnly o => "o" + o.Ticks.ToString(CultureInfo.InvariantCulture),
        TimeSpan p => "p" + p.Ticks.ToString(CultureInfo.InvariantCulture),
        IFormattable f => "v" + f.ToString(null, CultureInfo.InvariantCulture),
        _ => "s" + value,
    };

    private static Box? DecodeValue(string part, Type type)
    {
        if (part.Length == 0) return null;
        var body = part[1..];
        try
        {
            object? value = part[0] switch
            {
                'n' => null,
                's' when type == typeof(string) || type == typeof(object) => body,
                's' => Convert.ChangeType(body, type, CultureInfo.InvariantCulture),   // a value the encoder had no case for
                'x' when type == typeof(byte[]) => Base64Url.DecodeFromChars(body),
                'c' when type == typeof(char) => (char)int.Parse(body, CultureInfo.InvariantCulture),
                'e' => Encoding.UTF8.GetString(Base64Url.DecodeFromChars(body)),
                'b' => body == "1",
                'g' => Guid.ParseExact(body, "N"),
                't' when type == typeof(DateTime) => new DateTime(long.Parse(body, CultureInfo.InvariantCulture), DateTimeKind.Utc),
                't' => new DateTimeOffset(long.Parse(body, CultureInfo.InvariantCulture), TimeSpan.Zero),
                'd' => DateOnly.FromDayNumber(int.Parse(body, CultureInfo.InvariantCulture)),
                'o' => new TimeOnly(long.Parse(body, CultureInfo.InvariantCulture)),
                'p' => new TimeSpan(long.Parse(body, CultureInfo.InvariantCulture)),
                'u' when type.IsEnum && Enum.GetUnderlyingType(type) == typeof(ulong) => Enum.ToObject(type, ulong.Parse(body, CultureInfo.InvariantCulture)),
                'i' when type.IsEnum => Enum.ToObject(type, long.Parse(body, CultureInfo.InvariantCulture)),
                'i' or 'v' => Convert.ChangeType(body, type, CultureInfo.InvariantCulture),
                _ => throw new FormatException(),
            };
            // A cursor edited to carry another type for a column (text where a number sorts) would reach the database as a
            // mismatched parameter; it is refused here instead.
            if (value is not null && type != typeof(object) && !type.IsInstanceOfType(value)) return null;
            return new Box(value);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            return null;
        }
    }

    private sealed record Box(object? Value);
}
