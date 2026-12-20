using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CL.Storage.Configuration;
using CL.Storage.Models;

namespace CL.Storage.PublicUrls;

/// <summary>
/// The token checked by Cloudflare's <c>is_timed_hmac_valid_v0(secret, http.request.uri, ttl,
/// http.request.timestamp.sec, separatorLength, "s")</c>: <c>&lt;path&gt;?verify=&lt;ts&gt;-&lt;mac&gt;</c>.
/// </summary>
/// <remarks>
/// <para>
/// The MAC is HMAC-SHA256, keyed with the secret's UTF-8 bytes, of everything before the separator
/// (<c>?verify=</c>; the path, and any query in front of it) followed directly by the 10-digit Unix timestamp. With
/// the <c>s</c> flag it is URL-safe base64 without padding: 43 characters. This is the layout of Cloudflare's
/// Worker example "Sign requests", which its documentation calls compatible with the WAF function; the function's
/// reference does not name the hash, so confirm it once against a live rule (see the docs page).
/// </para>
/// <para>The URL carries no key ID: every configured key is tried, so a rotation needs no change in the URL.</para>
/// </remarks>
internal sealed class CloudflareHmacUrlSigner : StorageUrlSigner
{
    public static readonly CloudflareHmacUrlSigner Instance = new();

    public override StorageUrlSigningScheme Scheme => StorageUrlSigningScheme.CloudflareHmac;

    public override bool SupportsExtras => false;

    public override void AppendToken(StringBuilder url, in StorageUrlSignRequest request)
    {
        Span<char> timestamp = stackalloc char[20];
        request.IssuedAt.TryFormat(timestamp, out var digits, provider: CultureInfo.InvariantCulture);
        Span<byte> mac = stackalloc byte[32];
        ComputeMac(request.Key.Key, mac, request.UrlPath, timestamp[..digits]);
        url.Append('?').Append(request.ParameterName).Append('=').Append(timestamp[..digits]).Append('-');
        AppendMac(url, mac);
    }

    public override StoragePublicUrlVerification Verify(StoragePublicUrlPolicy policy, in StorageUrlVerifyRequest request)
    {
        var failure = FindToken(request.Query, policy.ParameterName, request.StoragePath, out var before, out var value);
        if (failure is not null)
            return failure;
        // <10 digits>-<43 characters>, as the WAF function reads it.
        if (value.Length != 54 || value[10] != '-' || value.AsSpan(0, 10).ContainsAnyExceptInRange('0', '9'))
            return new StoragePublicUrlVerification.Malformed("the token is not '<10-digit timestamp>-<43-character MAC>'");
        Span<byte> presented = stackalloc byte[32];
        if (!TryDecodeMac(value.AsSpan(11), presented))
            return new StoragePublicUrlVerification.Malformed("the token's MAC is not URL-safe base64 of 32 bytes");
        var timestamp = value.AsSpan(0, 10);
        var issuedAt = long.Parse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture);

        Span<byte> expected = stackalloc byte[32];
        StorageUrlSigningKey? match = null;
        foreach (var key in policy.Keys)
        {
            if (before.Length == 0)
                ComputeMac(key.Key, expected, request.UrlPath, timestamp);
            else
                ComputeMac(key.Key, expected, request.UrlPath, "?", before, timestamp);
            if (CryptographicOperations.FixedTimeEquals(expected, presented) && match is null)
                match = key;
        }
        if (match is null)
            return new StoragePublicUrlVerification.BadSignature();
        return CheckTimes(policy, match, issuedAt, issuedAt + policy.LifetimeSeconds, request.Now, request.StoragePath);
    }
}
