using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CL.Storage.Configuration;
using CL.Storage.Models;

namespace CL.Storage.PublicUrls;

/// <summary>
/// S3 query-signed GET URLs (AWS Signature Version 4 query authentication), checked by the S3-compatible server itself.
/// </summary>
/// <remarks>
/// <para>
/// The URL is <c>&lt;path&gt;?X-Amz-Algorithm=AWS4-HMAC-SHA256&amp;X-Amz-Credential=&lt;key id&gt;%2F&lt;day&gt;%2F&lt;region&gt;%2Fs3%2Faws4_request
/// &amp;X-Amz-Date=&lt;window start&gt;&amp;X-Amz-Expires=&lt;lifetime&gt;&amp;X-Amz-SignedHeaders=host[&amp;&lt;parameter&gt;=&lt;binding&gt;]&amp;X-Amz-Signature=&lt;hex&gt;</c>.
/// The canonical request is <c>GET</c>, the percent-encoded path, the sorted query without the signature, the
/// <c>host</c> header and <c>UNSIGNED-PAYLOAD</c>, as AWS documents for presigned URLs. The signing time is the start
/// of the window, so the URL stays the same for the whole window; the server accepts it until
/// <c>X-Amz-Date + X-Amz-Expires</c>.
/// </para>
/// <para>
/// The binding is an ordinary query parameter: Signature Version 4 signs every parameter, so the server refuses the URL
/// when it is changed or removed, without knowing what it means.
/// </para>
/// </remarks>
internal sealed class S3QueryUrlSigner : StorageUrlSigner
{
    public static readonly S3QueryUrlSigner Instance = new();

    private const string Algorithm = "AWS4-HMAC-SHA256";
    private const string SignatureParameter = "X-Amz-Signature";
    private const int MaximumExpiresSeconds = 7 * 24 * 3_600;

    public override StorageUrlSigningScheme Scheme => StorageUrlSigningScheme.S3Query;

    public override bool SupportsExtras => false;

    public override bool SupportsBinding => true;

    public override void AppendToken(StringBuilder url, in StorageUrlSignRequest request)
    {
        var date = FormatDate(request.IssuedAt);
        var scope = $"{date[..8]}/{request.Region}/s3/aws4_request";
        var parameters = new List<KeyValuePair<string, string>>(6)
        {
            new("X-Amz-Algorithm", Algorithm),
            new("X-Amz-Credential", $"{request.Key.Id}/{scope}"),
            new("X-Amz-Date", date),
            new("X-Amz-Expires", (request.ExpiresAt - request.IssuedAt).ToString(CultureInfo.InvariantCulture)),
            new("X-Amz-SignedHeaders", "host")
        };
        if (request.Extras?.Binding is { } binding)
            parameters.Add(new(request.ParameterName, binding));
        var query = CanonicalQuery(parameters);
        var signature = Sign(request.Key.SecretText, request.Region, date, scope, request.UrlPath, query, request.Host);
        url.Append('?').Append(query).Append('&').Append(SignatureParameter).Append('=').Append(signature);
    }

    public override StoragePublicUrlVerification Verify(StoragePublicUrlPolicy policy, in StorageUrlVerifyRequest request)
    {
        var parameters = new List<KeyValuePair<string, string>>();
        string? presented = null;
        foreach (var part in request.Query.Split('&'))
        {
            var equals = part.IndexOf('=');
            var rawName = equals < 0 ? part : part[..equals];
            var rawValue = equals < 0 ? string.Empty : part[(equals + 1)..];
            if (!StorageUrlEncoding.TryDecode(rawName, out var name) || !StorageUrlEncoding.TryDecode(rawValue, out var value))
                return new StoragePublicUrlVerification.Malformed("the query has invalid percent-encoding");
            if (name.Length == 0)
                return new StoragePublicUrlVerification.Malformed("the query has an empty parameter name");
            if (name == SignatureParameter)
            {
                if (presented is not null)
                    return new StoragePublicUrlVerification.Malformed("X-Amz-Signature appears more than once");
                presented = value;
                continue;
            }
            parameters.Add(new(name, value));
        }
        if (presented is null)
            return new StoragePublicUrlVerification.Missing(request.StoragePath);
        if (presented.Length != 64 || presented.AsSpan().ContainsAnyExcept("0123456789abcdef"))
            return new StoragePublicUrlVerification.Malformed("X-Amz-Signature is not 64 lowercase hex characters");

        string? Single(string name)
        {
            string? found = null;
            foreach (var parameter in parameters)
            {
                if (parameter.Key != name) continue;
                if (found is not null) return null;
                found = parameter.Value;
            }
            return found;
        }
        var algorithm = Single("X-Amz-Algorithm");
        var credential = Single("X-Amz-Credential");
        var date = Single("X-Amz-Date");
        var expiresText = Single("X-Amz-Expires");
        var signedHeaders = Single("X-Amz-SignedHeaders");
        if (algorithm != Algorithm || credential is null || date is null || expiresText is null || signedHeaders != "host")
            return new StoragePublicUrlVerification.Malformed("the S3 signature parameters are missing, repeated or not AWS4-HMAC-SHA256 over 'host'");
        if (!DateTimeOffset.TryParseExact(date, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var signedAt))
            return new StoragePublicUrlVerification.Malformed("X-Amz-Date is not yyyyMMddTHHmmssZ");
        if (!int.TryParse(expiresText, NumberStyles.None, CultureInfo.InvariantCulture, out var expires) ||
            expires is < 1 or > MaximumExpiresSeconds || expires > policy.LifetimeSeconds)
            return new StoragePublicUrlVerification.Malformed("X-Amz-Expires is outside 1 second and the configured lifetime");

        var credentialParts = credential.Split('/');
        if (credentialParts.Length != 5 || credentialParts[1] != date[..8] || credentialParts[2] != policy.Region ||
            credentialParts[3] != "s3" || credentialParts[4] != "aws4_request")
            return new StoragePublicUrlVerification.Malformed("X-Amz-Credential is not '<key id>/<day>/<region>/s3/aws4_request' for this region");
        StorageUrlSigningKey? key = null;
        foreach (var candidate in policy.Keys)
        {
            if (candidate.Id == credentialParts[0]) key = candidate;
        }
        if (key is null)
            return new StoragePublicUrlVerification.UnknownKey(credentialParts[0]);

        var scope = string.Join('/', credentialParts, 1, 4);
        var expected = Sign(key.SecretText, policy.Region, date, scope, request.UrlPath, CanonicalQuery(parameters), policy.Host);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(presented)))
            return new StoragePublicUrlVerification.BadSignature();
        var issuedAt = signedAt.ToUnixTimeSeconds();
        return CheckTimes(policy, key, issuedAt, issuedAt + expires, request.Now, request.StoragePath);
    }

    private static string FormatDate(long unixSeconds) =>
        DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The parameters percent-encoded (RFC 3986, uppercase hex) and sorted by name, then value.</summary>
    private static string CanonicalQuery(List<KeyValuePair<string, string>> parameters)
    {
        var encoded = parameters
            .Select(parameter => (Name: Encode(parameter.Key), Value: Encode(parameter.Value)))
            .OrderBy(parameter => parameter.Name, StringComparer.Ordinal)
            .ThenBy(parameter => parameter.Value, StringComparer.Ordinal);
        return string.Join('&', encoded.Select(parameter => parameter.Name + "=" + parameter.Value));
    }

    private static string Encode(string value) =>
        StorageUrlEncoding.Encode(value) ?? throw new ArgumentException("The value is not valid UTF-16.", nameof(value));

    /// <summary>The Signature Version 4 signature of a presigned GET, as lowercase hex.</summary>
    private static string Sign(string secret, string region, string date, string scope, string urlPath, string query, string host)
    {
        var canonical = $"GET\n{urlPath}\n{query}\nhost:{host}\n\nhost\nUNSIGNED-PAYLOAD";
        var toSign = $"{Algorithm}\n{date}\n{scope}\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var key = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + secret), Encoding.UTF8.GetBytes(date[..8]));
        key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(region));
        key = HMACSHA256.HashData(key, "s3"u8);
        key = HMACSHA256.HashData(key, "aws4_request"u8);
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));
    }
}
