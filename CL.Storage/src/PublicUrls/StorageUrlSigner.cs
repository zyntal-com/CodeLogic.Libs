using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using CL.Storage.Configuration;
using CL.Storage.Models;

namespace CL.Storage.PublicUrls;

/// <summary>One signing key, its secret already encoded as the HMAC key.</summary>
internal sealed class StorageUrlSigningKey(string id, string secret)
{
    public string Id { get; } = id;
    /// <summary>The secret as UTF-8 bytes: the HMAC key.</summary>
    public byte[] Key { get; } = Encoding.UTF8.GetBytes(secret);
    /// <summary>The secret text, for an edge rule built with secrets on explicit request only.</summary>
    public string SecretText { get; } = secret;
    public override string ToString() => $"SigningKey {{ Id = {Id} }}";
}

/// <summary>What a signer needs to add a token to one URL.</summary>
/// <param name="UrlPath">The percent-encoded URL path, starting with <c>/</c>.</param>
/// <param name="Segments">The encoded segments of <paramref name="UrlPath"/>.</param>
/// <param name="RootSegmentCount">How many leading segments belong to the connection's root URL.</param>
/// <param name="IssuedAt">The start of the signing window, in Unix seconds.</param>
/// <param name="ExpiresAt">When the token expires, in Unix seconds.</param>
/// <param name="Key">The signing key.</param>
/// <param name="ParameterName">The token query parameter.</param>
/// <param name="Extras">The prepared extras, or null.</param>
/// <param name="Host">The base URL's host and non-default port, lowercase (the S3 <c>Host</c> header).</param>
/// <param name="Region">The S3 signing region.</param>
internal readonly record struct StorageUrlSignRequest(
    string UrlPath,
    string[] Segments,
    int RootSegmentCount,
    long IssuedAt,
    long ExpiresAt,
    StorageUrlSigningKey Key,
    string ParameterName,
    StoragePreparedUrlOptions? Extras,
    string Host = "",
    string Region = "");

/// <summary>What a signer needs to check the token of one request.</summary>
/// <param name="UrlPath">The request's URL path in canonical encoding.</param>
/// <param name="Segments">Its canonically encoded segments.</param>
/// <param name="DecodedSegments">Its decoded segments.</param>
/// <param name="RootSegmentCount">How many leading segments belong to the connection's root URL.</param>
/// <param name="StoragePath">The connection-relative object path.</param>
/// <param name="Query">The query string after <c>?</c>.</param>
/// <param name="Now">The time to check against, in Unix seconds.</param>
/// <param name="ClientAddress">The client's address in canonical text, when given.</param>
internal readonly record struct StorageUrlVerifyRequest(
    string UrlPath,
    string[] Segments,
    string[] DecodedSegments,
    int RootSegmentCount,
    string StoragePath,
    string Query,
    long Now,
    string? ClientAddress);

/// <summary>Validated per-URL extras.</summary>
/// <param name="DownloadName">The download name.</param>
/// <param name="Disposition">The presentation.</param>
/// <param name="ScopePath">The connection-relative scope folder.</param>
/// <param name="ClientAddress">The client address in canonical text.</param>
/// <param name="Binding">The opaque value signed into an S3 query URL.</param>
internal sealed record StoragePreparedUrlOptions(
    string? DownloadName,
    StorageContentDisposition? Disposition,
    string? ScopePath,
    string? ClientAddress,
    string? Binding = null);

/// <summary>
/// A signing scheme: how a token is added to a URL and checked again. A new scheme is a new subclass and a case in
/// <see cref="For"/>; the policy does everything around it (paths, prefixes, windows, keys).
/// </summary>
internal abstract class StorageUrlSigner
{
    public abstract StorageUrlSigningScheme Scheme { get; }

    /// <summary>Whether the scheme can carry signed extras (download name, scope, client address).</summary>
    public abstract bool SupportsExtras { get; }

    /// <summary>Whether the scheme can carry <see cref="StoragePublicUrlOptions.Binding"/>.</summary>
    public virtual bool SupportsBinding => false;

    /// <summary>Appends <c>?</c> and the token to <paramref name="url"/>, which ends with the URL path.</summary>
    public abstract void AppendToken(StringBuilder url, in StorageUrlSignRequest request);

    /// <summary>Checks the token of a request whose path is signed and whose query is not empty.</summary>
    public abstract StoragePublicUrlVerification Verify(StoragePublicUrlPolicy policy, in StorageUrlVerifyRequest request);

    public static StorageUrlSigner? For(StorageUrlSigningScheme scheme) => scheme switch
    {
        StorageUrlSigningScheme.None => null,
        StorageUrlSigningScheme.CloudflareHmac => CloudflareHmacUrlSigner.Instance,
        StorageUrlSigningScheme.Hmac => HmacV1UrlSigner.Instance,
        StorageUrlSigningScheme.S3Query => S3QueryUrlSigner.Instance,
        _ => throw new ArgumentOutOfRangeException(nameof(scheme), scheme, "Unknown signing scheme.")
    };

    /// <summary>
    /// Finds the token parameter: the query must hold it exactly once, as its last parameter.
    /// </summary>
    /// <returns>Null when it is there (with the text before it and its value), else the failure.</returns>
    protected static StoragePublicUrlVerification? FindToken(
        string query,
        string parameterName,
        string storagePath,
        out string before,
        out string value)
    {
        before = string.Empty;
        value = string.Empty;
        var count = 0;
        var lastIndex = -1;
        var lastStart = 0;
        var parameterCount = 0;
        var start = 0;
        while (start <= query.Length)
        {
            var end = query.IndexOf('&', start);
            if (end < 0) end = query.Length;
            var part = query.AsSpan(start, end - start);
            var equals = part.IndexOf('=');
            var name = equals < 0 ? part : part[..equals];
            if (name.SequenceEqual(parameterName))
            {
                count++;
                lastIndex = parameterCount;
                lastStart = start;
            }
            parameterCount++;
            start = end + 1;
        }
        if (count == 0)
            return new StoragePublicUrlVerification.Missing(storagePath);
        if (count > 1)
            return new StoragePublicUrlVerification.Malformed($"the '{parameterName}' parameter appears more than once");
        if (lastIndex != parameterCount - 1)
            return new StoragePublicUrlVerification.Malformed($"the '{parameterName}' parameter must be the last one");
        before = lastStart == 0 ? string.Empty : query[..(lastStart - 1)];
        var token = query.AsSpan(lastStart + parameterName.Length);
        if (token.IsEmpty || token[0] != '=')
            return new StoragePublicUrlVerification.Malformed($"the '{parameterName}' parameter has no value");
        value = token[1..].ToString();
        return null;
    }

    /// <summary>Decodes a 43-character URL-safe base64 MAC; false unless it is exactly the canonical encoding of 32 bytes.</summary>
    protected static bool TryDecodeMac(ReadOnlySpan<char> text, Span<byte> mac)
    {
        if (text.Length != 43) return false;
        foreach (var character in text)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
                return false;
        }
        if (Base64Url.DecodeFromChars(text, mac, out _, out var written) != OperationStatus.Done || written != 32)
            return false;
        // The last character carries two unused bits; only the canonical one is accepted.
        Span<char> again = stackalloc char[43];
        return Base64Url.EncodeToChars(mac, again) == 43 && again.SequenceEqual(text);
    }

    /// <summary>Appends the MAC as 43 URL-safe base64 characters without padding.</summary>
    protected static void AppendMac(StringBuilder builder, ReadOnlySpan<byte> mac)
    {
        Span<char> text = stackalloc char[43];
        Base64Url.EncodeToChars(mac, text);
        builder.Append(text);
    }

    /// <summary>The 32-byte HMAC-SHA256 of the concatenated parts, encoded as UTF-8.</summary>
    protected static void ComputeMac(byte[] key, Span<byte> mac, ReadOnlySpan<char> part1, ReadOnlySpan<char> part2,
        ReadOnlySpan<char> part3 = default, ReadOnlySpan<char> part4 = default, ReadOnlySpan<char> part5 = default,
        ReadOnlySpan<char> part6 = default, ReadOnlySpan<char> part7 = default)
    {
        var length = Encoding.UTF8.GetMaxByteCount(part1.Length + part2.Length + part3.Length + part4.Length +
            part5.Length + part6.Length + part7.Length);
        byte[]? rented = null;
        Span<byte> buffer = length <= 1_024 ? stackalloc byte[1_024] : (rented = ArrayPool<byte>.Shared.Rent(length));
        try
        {
            var written = 0;
            written += Encoding.UTF8.GetBytes(part1, buffer[written..]);
            written += Encoding.UTF8.GetBytes(part2, buffer[written..]);
            written += Encoding.UTF8.GetBytes(part3, buffer[written..]);
            written += Encoding.UTF8.GetBytes(part4, buffer[written..]);
            written += Encoding.UTF8.GetBytes(part5, buffer[written..]);
            written += Encoding.UTF8.GetBytes(part6, buffer[written..]);
            written += Encoding.UTF8.GetBytes(part7, buffer[written..]);
            HMACSHA256.HashData(key, buffer[..written], mac);
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Checks the token's times after its MAC matched: not issued beyond the skew ahead, not expired.</summary>
    protected static StoragePublicUrlVerification CheckTimes(
        StoragePublicUrlPolicy policy,
        StorageUrlSigningKey key,
        long issuedAt,
        long expiresAt,
        long now,
        string storagePath)
    {
        if (issuedAt > now + policy.ClockSkewSeconds)
            return new StoragePublicUrlVerification.NotYetValid(DateTimeOffset.FromUnixTimeSeconds(issuedAt));
        if (now >= expiresAt + policy.ClockSkewSeconds)
            return new StoragePublicUrlVerification.Expired(DateTimeOffset.FromUnixTimeSeconds(expiresAt));
        return new StoragePublicUrlVerification.Valid(key.Id, DateTimeOffset.FromUnixTimeSeconds(expiresAt), storagePath);
    }
}
