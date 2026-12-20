using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CL.Storage.Configuration;
using CL.Storage.Models;

namespace CL.Storage.PublicUrls;

/// <summary>
/// The library's own token, version 1:
/// <c>&lt;path&gt;?exp=&lt;unix&gt;&amp;kid=&lt;key&gt;[&amp;scope=&lt;n&gt;][&amp;dl=&lt;name&gt;][&amp;disp=inline|attachment][&amp;ip=1]&amp;verify=v1.&lt;mac&gt;</c>.
/// </summary>
/// <remarks>
/// <para>
/// The MAC is HMAC-SHA256, keyed with the secret's UTF-8 bytes, of the UTF-8 text
/// <c>"CLS-HMAC-v1\n" + signedPath + "\n" + query + "\n" + clientAddress</c>: <c>signedPath</c> is the percent-encoded
/// URL path, or for a folder token (<c>scope=n</c>) its first <c>n</c> segments with a trailing <c>/</c>;
/// <c>query</c> is the query text before <c>&amp;verify=</c> exactly as sent; <c>clientAddress</c> is empty unless
/// <c>ip=1</c>. It is written as 43 URL-safe base64 characters after <c>v1.</c>. Every parameter is in the signed
/// text, so nothing can be added, removed or reordered.
/// </para>
/// <para>
/// <c>exp</c> is when the token expires; it becomes acceptable at <c>exp - Lifetime</c>. <c>dl</c> is the download
/// name in the URL's percent-encoding; <c>ip=1</c> binds the token to the client address (IPv4, or IPv6 in RFC 5952
/// form; an IPv4-mapped IPv6 address counts as IPv4).
/// </para>
/// </remarks>
internal sealed class HmacV1UrlSigner : StorageUrlSigner
{
    public static readonly HmacV1UrlSigner Instance = new();
    private const string Domain = "CLS-HMAC-v1\n";
    private const string Version = "v1.";
    private const int MaxDownloadNameLength = 255;

    public override StorageUrlSigningScheme Scheme => StorageUrlSigningScheme.Hmac;

    public override bool SupportsExtras => true;

    public override void AppendToken(StringBuilder url, in StorageUrlSignRequest request)
    {
        var query = new StringBuilder(96);
        query.Append("exp=").Append(request.ExpiresAt.ToString(CultureInfo.InvariantCulture))
            .Append("&kid=").Append(request.Key.Id);
        var signedPath = request.UrlPath;
        if (request.Extras is { } extras)
        {
            if (extras.ScopePath is not null)
            {
                // The scope folder's segments follow the connection root's in the URL path.
                var scopeSegments = request.RootSegmentCount + extras.ScopePath.Count(character => character == '/') + 1;
                query.Append("&scope=").Append(scopeSegments.ToString(CultureInfo.InvariantCulture));
                signedPath = ScopePrefix(request.Segments, scopeSegments);
            }
            if (extras.DownloadName is not null)
            {
                query.Append("&dl=");
                StorageUrlEncoding.TryAppend(query, extras.DownloadName);
            }
            if (extras.Disposition is { } disposition)
                query.Append("&disp=").Append(DispositionText(disposition));
            if (extras.ClientAddress is not null)
                query.Append("&ip=1");
        }
        var queryText = query.ToString();
        Span<byte> mac = stackalloc byte[32];
        ComputeMac(request.Key.Key, mac, Domain, signedPath, "\n", queryText, "\n", request.Extras?.ClientAddress ?? string.Empty);
        url.Append('?').Append(queryText).Append('&').Append(request.ParameterName).Append('=').Append(Version);
        AppendMac(url, mac);
    }

    private static string ScopePrefix(string[] segments, int count) => "/" + string.Join('/', segments, 0, count) + "/";

    private static string DispositionText(StorageContentDisposition disposition) => disposition switch
    {
        StorageContentDisposition.Inline => "inline",
        StorageContentDisposition.Attachment => "attachment",
        _ => throw new ArgumentOutOfRangeException(nameof(disposition), disposition, "Unknown disposition.")
    };

    public override StoragePublicUrlVerification Verify(StoragePublicUrlPolicy policy, in StorageUrlVerifyRequest request)
    {
        var failure = FindToken(request.Query, policy.ParameterName, request.StoragePath, out var before, out var value);
        if (failure is not null)
            return failure;
        if (!value.StartsWith(Version, StringComparison.Ordinal))
            return new StoragePublicUrlVerification.Malformed("the token is not a version 1 token ('v1.')");
        Span<byte> presented = stackalloc byte[32];
        if (!TryDecodeMac(value.AsSpan(Version.Length), presented))
            return new StoragePublicUrlVerification.Malformed("the token's MAC is not URL-safe base64 of 32 bytes");

        long? expiresAt = null;
        string? keyId = null, downloadName = null;
        int? scope = null;
        StorageContentDisposition? disposition = null;
        var bound = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in before.Split('&'))
        {
            var equals = part.IndexOf('=');
            var name = equals < 0 ? part : part[..equals];
            var text = equals < 0 ? null : part[(equals + 1)..];
            if (!seen.Add(name))
                return new StoragePublicUrlVerification.Malformed($"the '{Safe(name)}' parameter appears more than once");
            switch (name)
            {
                case "exp" when text is { Length: >= 1 and <= 12 } && text.All(char.IsAsciiDigit):
                    expiresAt = long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
                    break;
                case "kid" when StoragePublicUrlValidation.IsValidKeyId(text):
                    keyId = text;
                    break;
                case "scope" when text is { Length: >= 1 and <= 3 } && text.All(char.IsAsciiDigit):
                    scope = int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
                    break;
                case "dl" when text is not null && StorageUrlEncoding.TryDecode(text, out var decoded) && IsValidDownloadName(decoded):
                    downloadName = decoded;
                    break;
                case "disp" when text is "inline" or "attachment":
                    disposition = text == "inline" ? StorageContentDisposition.Inline : StorageContentDisposition.Attachment;
                    break;
                case "ip" when text == "1":
                    bound = true;
                    break;
                default:
                    return new StoragePublicUrlVerification.Malformed(
                        StoragePublicUrlValidation.HmacParameterNames.Contains(name, StringComparer.Ordinal)
                            ? $"the '{name}' parameter has an invalid value"
                            : $"the query has an unexpected parameter '{Safe(name)}'");
            }
        }
        if (expiresAt is null || keyId is null)
            return new StoragePublicUrlVerification.Malformed("the token needs 'exp' and 'kid'");

        var signedPath = request.UrlPath;
        string? scopePath = null;
        if (scope is { } count)
        {
            // A folder inside the connection and above the object.
            if (count <= request.RootSegmentCount || count >= request.Segments.Length)
                return new StoragePublicUrlVerification.Malformed("the token's scope does not cover this object");
            signedPath = ScopePrefix(request.Segments, count);
            scopePath = string.Join('/', request.DecodedSegments, request.RootSegmentCount, count - request.RootSegmentCount);
        }
        if (bound && request.ClientAddress is null)
            return new StoragePublicUrlVerification.Malformed("the token is bound to a client address, but none was given");

        StorageUrlSigningKey? key = null;
        foreach (var candidate in policy.Keys)
        {
            if (string.Equals(candidate.Id, keyId, StringComparison.Ordinal))
            {
                key = candidate;
                break;
            }
        }
        if (key is null)
            return new StoragePublicUrlVerification.UnknownKey(keyId);

        Span<byte> expected = stackalloc byte[32];
        ComputeMac(key.Key, expected, Domain, signedPath, "\n", before, "\n", bound ? request.ClientAddress! : string.Empty);
        if (!CryptographicOperations.FixedTimeEquals(expected, presented))
            return new StoragePublicUrlVerification.BadSignature();

        var result = CheckTimes(policy, key, expiresAt.Value - policy.LifetimeSeconds, expiresAt.Value, request.Now, request.StoragePath);
        return result is StoragePublicUrlVerification.Valid valid
            ? valid with { DownloadName = downloadName, Disposition = disposition, ScopePath = scopePath }
            : result;
    }

    internal static bool IsValidDownloadName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= MaxDownloadNameLength &&
        !name.Any(character => char.IsControl(character) || character is '/' or '\\') &&
        StorageUrlEncoding.Encode(name) is not null;

    /// <summary>A parameter name from the request, cut and stripped so it can go in a log line.</summary>
    private static string Safe(string name)
    {
        var cut = name.Length > 32 ? name[..32] : name;
        return new string(cut.Select(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' ? character : '?').ToArray());
    }
}
