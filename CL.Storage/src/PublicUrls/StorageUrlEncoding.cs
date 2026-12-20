using System.Buffers;
using System.Text;
using CL.Storage.Abstractions;

namespace CL.Storage.PublicUrls;

/// <summary>
/// The one percent-encoding public URLs use: every character outside the RFC 3986 unreserved set
/// (<c>A-Z a-z 0-9 - . _ ~</c>) is written as its UTF-8 bytes in uppercase <c>%XX</c>, once.
/// </summary>
/// <remarks>
/// The form is a fixed point of URL normalization (Cloudflare's "RFC 3986" and "Cloudflare" types alike): nothing
/// unreserved is encoded, so nothing is decoded; reserved characters are always encoded and normalization leaves
/// encoded reserved characters alone; the hex is already uppercase. So the path a token signs is the path the
/// edge checks.
/// </remarks>
internal static class StorageUrlEncoding
{
    private const string Hex = "0123456789ABCDEF";

    public static bool IsUnreserved(char value) =>
        char.IsAsciiLetterOrDigit(value) || value is '-' or '.' or '_' or '~';

    /// <summary>Appends <paramref name="value"/> percent-encoded; false for an unpaired surrogate.</summary>
    public static bool TryAppend(StringBuilder builder, ReadOnlySpan<char> value)
    {
        var plain = 0;
        while (plain < value.Length && IsUnreserved(value[plain])) plain++;
        builder.Append(value[..plain]);
        if (plain == value.Length) return true;

        Span<byte> utf8 = stackalloc byte[4];
        var rest = value[plain..];
        while (!rest.IsEmpty)
        {
            if (IsUnreserved(rest[0]))
            {
                builder.Append(rest[0]);
                rest = rest[1..];
                continue;
            }
            if (Rune.DecodeFromUtf16(rest, out var rune, out var consumed) != OperationStatus.Done)
                return false;
            var written = rune.EncodeToUtf8(utf8);
            foreach (var octet in utf8[..written])
                builder.Append('%').Append(Hex[octet >> 4]).Append(Hex[octet & 0xF]);
            rest = rest[consumed..];
        }
        return true;
    }

    /// <summary>Returns <paramref name="value"/> percent-encoded, or null for an unpaired surrogate.</summary>
    public static string? Encode(string value)
    {
        var plain = 0;
        while (plain < value.Length && IsUnreserved(value[plain])) plain++;
        if (plain == value.Length) return value;
        var builder = new StringBuilder(value.Length * 3);
        return TryAppend(builder, value) ? builder.ToString() : null;
    }

    /// <summary>
    /// Decodes a percent-encoded path segment or query value strictly: every <c>%</c> starts two hex digits and the
    /// bytes are valid UTF-8. Literal characters stay as they are (a client may send a reserved one unencoded).
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<char> encoded, out string decoded)
    {
        if (encoded.IndexOf('%') < 0)
        {
            decoded = encoded.ToString();
            return true;
        }

        decoded = string.Empty;
        var bytes = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(encoded.Length));
        try
        {
            var length = 0;
            Span<byte> one = stackalloc byte[4];
            for (var i = 0; i < encoded.Length; i++)
            {
                if (encoded[i] == '%')
                {
                    if (i + 2 >= encoded.Length || !TryHex(encoded[i + 1], out var high) || !TryHex(encoded[i + 2], out var low))
                        return false;
                    bytes[length++] = (byte)((high << 4) | low);
                    i += 2;
                    continue;
                }
                if (Rune.DecodeFromUtf16(encoded[i..], out var rune, out var consumed) != OperationStatus.Done)
                    return false;
                var written = rune.EncodeToUtf8(one);
                one[..written].CopyTo(bytes.AsSpan(length));
                length += written;
                i += consumed - 1;
            }
            try
            {
                decoded = StrictUtf8.GetString(bytes, 0, length);
                return true;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static bool TryHex(char value, out int digit)
    {
        digit = value switch
        {
            >= '0' and <= '9' => value - '0',
            >= 'A' and <= 'F' => value - 'A' + 10,
            >= 'a' and <= 'f' => value - 'a' + 10,
            _ => -1
        };
        return digit >= 0;
    }

    /// <summary>
    /// Checks a connection-relative object path or prefix for public URLs, more strictly than
    /// <see cref="StoragePath.Normalize"/>: an edge may normalize empty segments (<c>//</c>), <c>.</c> and <c>..</c>,
    /// and backslashes differently from the signer, so they are refused instead of being cleaned up. One leading
    /// <c>/</c> is allowed; a trailing one only for a prefix.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="isPrefix">Whether a trailing <c>/</c> is allowed.</param>
    /// <param name="normalized">The path without its leading and trailing <c>/</c>.</param>
    /// <param name="error">Why the path is refused.</param>
    public static bool TryValidatePath(string? path, bool isPrefix, out string normalized, out string error)
    {
        normalized = string.Empty;
        error = string.Empty;
        if (path is null)
        {
            error = "the path is null";
            return false;
        }
        var value = path.AsSpan();
        if (value.StartsWith('/')) value = value[1..];
        if (isPrefix && value.EndsWith('/')) value = value[..^1];
        if (value.IsEmpty)
        {
            error = "the path is empty";
            return false;
        }
        if (StoragePath.IndexOfControlCharacter(value) >= 0)
        {
            error = "the path contains a control character";
            return false;
        }
        if (value.Contains('\\'))
        {
            error = "the path contains a backslash";
            return false;
        }
        foreach (var range in value.Split('/'))
        {
            var segment = value[range];
            if (segment.IsEmpty)
            {
                error = "the path contains an empty segment ('//')";
                return false;
            }
            if (segment is "." or "..")
            {
                error = "the path contains a '.' or '..' segment";
                return false;
            }
        }
        // The provider-neutral rules still apply (and leave such a path unchanged).
        var portable = StoragePath.Normalize(value.ToString());
        if (portable.IsFailure || !value.SequenceEqual(portable.Value))
        {
            error = "the path is not a valid storage path";
            return false;
        }
        if (HasUnpairedSurrogate(portable.Value))
        {
            error = "the path contains an unpaired surrogate";
            return false;
        }
        normalized = portable.Value!;
        return true;
    }

    /// <summary>Whether the text has a surrogate without its partner, which has no UTF-8 form.</summary>
    private static bool HasUnpairedSurrogate(ReadOnlySpan<char> value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            if (char.IsHighSurrogate(value[index]) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
                index++;
            else if (char.IsSurrogate(value[index]))
                return true;
        }
        return false;
    }
}
