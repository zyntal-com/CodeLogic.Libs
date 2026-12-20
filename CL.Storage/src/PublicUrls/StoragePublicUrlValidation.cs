using System.Text;
using CL.Storage.Configuration;

namespace CL.Storage.PublicUrls;

/// <summary>Validation of <see cref="StoragePublicUrlConfig"/>. No message ever contains a secret.</summary>
internal static class StoragePublicUrlValidation
{
    /// <summary>A link handed out at the very end of a window keeps at least this long.</summary>
    public const int MinimumRemainingSeconds = 300;
    /// <summary>The longest accepted lifetime: seven days.</summary>
    public const int MaximumLifetimeSeconds = 7 * 24 * 3_600;
    public const int MaximumClockSkewSeconds = 900;
    public const int MinimumSecretBytes = 32;

    /// <summary>The shortest secret access key an S3Query key may have.</summary>
    public const int MinimumS3SecretBytes = 8;

    /// <summary>The query parameters of an Hmac (v1) token besides the token itself.</summary>
    public static readonly string[] HmacParameterNames = ["exp", "kid", "scope", "dl", "disp", "ip"];

    public static IEnumerable<string> Errors(StoragePublicUrlConfig config, string prefix)
    {
        var signing = config.Signing ?? new StorageUrlSigningConfig();
        if (!Enum.IsDefined(config.AppendMountPrefix))
            yield return $"{prefix}AppendMountPrefix must be Auto, Always or Never";
        if (!Enum.IsDefined(signing.Scheme))
            yield return $"{prefix}Signing.Scheme must be None, CloudflareHmac, Hmac or S3Query";
        var signed = signing.Scheme != StorageUrlSigningScheme.None;

        if (!config.IsEnabled)
        {
            if (signed)
                yield return $"{prefix}BaseUrl is required when Signing.Scheme is {signing.Scheme}";
        }
        else
        {
            TryParseBaseUrl(config.BaseUrl!, config.RequireHttps, out _, out var baseErrors);
            foreach (var error in baseErrors)
                yield return prefix + error;
        }

        foreach (var error in SigningErrors(signing, signed))
            yield return $"{prefix}Signing.{error}";
    }

    private static IEnumerable<string> SigningErrors(StorageUrlSigningConfig signing, bool signed)
    {
        var keys = signing.Keys ?? [];
        if (signed && keys.Count == 0)
            yield return $"Keys needs at least one key when Scheme is {signing.Scheme}";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < keys.Count; index++)
        {
            var key = keys[index];
            if (key is null)
            {
                yield return $"Keys[{index}] is required";
                continue;
            }
            if (!IsValidKeyId(key.KeyId))
            {
                yield return $"Keys[{index}].KeyId must be 1 to 32 ASCII letters, digits, '.', '-' or '_'";
                continue;
            }
            var name = $"Keys[{index}] ('{key.KeyId}')";
            if (!seen.Add(key.KeyId))
                yield return $"{name}: the key ID is listed more than once";
            // Only lengths and character classes are reported, never the value.
            // An S3Query key is the server's own secret access key, whose length the server decides (MinIO allows 8).
            var minimum = signing.Scheme == StorageUrlSigningScheme.S3Query ? MinimumS3SecretBytes : MinimumSecretBytes;
            if (Encoding.UTF8.GetByteCount(key.Secret ?? string.Empty) < minimum)
                yield return $"{name}: Secret must be at least {minimum} bytes";
            else if (!IsValidSecret(key.Secret!))
                yield return $"{name}: Secret cannot contain control characters, '\"' or '\\'";
        }

        if (signing.WindowSeconds < 1)
            yield return "WindowSeconds must be at least 1";
        if (signing.LifetimeSeconds > MaximumLifetimeSeconds)
            yield return $"LifetimeSeconds cannot exceed {MaximumLifetimeSeconds} (seven days)";
        else if ((long)signing.LifetimeSeconds < (long)Math.Max(signing.WindowSeconds, 1) + MinimumRemainingSeconds)
            yield return $"LifetimeSeconds must be at least WindowSeconds + {MinimumRemainingSeconds}, so a link handed out at the end of a window still lasts five minutes";
        if (signing.ClockSkewSeconds is < 0 or > MaximumClockSkewSeconds)
            yield return $"ClockSkewSeconds must be between 0 and {MaximumClockSkewSeconds}";

        if (!IsValidParameterName(signing.ParameterName))
            yield return "ParameterName must be 1 to 32 ASCII letters, digits, '-' or '_'";
        else if (signing.Scheme == StorageUrlSigningScheme.Hmac && HmacParameterNames.Contains(signing.ParameterName, StringComparer.Ordinal))
            yield return $"ParameterName cannot be one of the Hmac token's own parameters ({string.Join(", ", HmacParameterNames)})";
        else if (signing.Scheme == StorageUrlSigningScheme.S3Query && signing.ParameterName.StartsWith("X-Amz-", StringComparison.OrdinalIgnoreCase))
            yield return "ParameterName cannot start with 'X-Amz-' (the S3 signature's own parameters)";
        if (signing.Scheme == StorageUrlSigningScheme.S3Query && !IsValidRegion(signing.Region))
            yield return "Region must be 1 to 32 lowercase ASCII letters, digits or '-'";

        foreach (var error in PrefixErrors(signing.SignedPrefixes, "SignedPrefixes"))
            yield return error;
        foreach (var error in PrefixErrors(signing.ExemptPrefixes, "ExemptPrefixes"))
            yield return error;
    }

    private static IEnumerable<string> PrefixErrors(List<string>? prefixes, string name)
    {
        for (var index = 0; index < (prefixes?.Count ?? 0); index++)
        {
            if (!StorageUrlEncoding.TryValidatePath(prefixes![index], isPrefix: true, out _, out var reason))
                yield return $"{name}[{index}] is invalid: {reason}";
        }
    }

    public static bool IsValidKeyId(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 32 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_');

    public static bool IsValidRegion(string? value) =>
        value is { Length: > 0 and <= 32 } && value.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    /// <summary>Whether a binding value is 1 to 128 RFC 3986 unreserved characters (it then needs no encoding).</summary>
    public static bool IsValidBinding(string? value) =>
        value is { Length: > 0 and <= 128 } && value.All(StorageUrlEncoding.IsUnreserved);

    public static bool IsValidParameterName(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 32 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static bool IsValidSecret(string value) =>
        !value.Any(character => char.IsControl(character) || character is '"' or '\\');

    /// <summary>The parts of a valid base URL.</summary>
    /// <param name="Origin">Scheme, host and non-default port, such as <c>https://cdn.example.com</c>.</param>
    /// <param name="Host">The host name, lowercase.</param>
    /// <param name="Segments">The decoded path segments.</param>
    public sealed record BaseUrlParts(string Origin, string Host, string[] Segments);

    public static bool TryParseBaseUrl(string value, bool requireHttps, out BaseUrlParts? parts, out List<string> errors)
    {
        parts = null;
        errors = [];
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrEmpty(uri.Host))
        {
            errors.Add("BaseUrl must be an absolute HTTP(S) URL");
            return false;
        }
        if (requireHttps && uri.Scheme != Uri.UriSchemeHttps)
            errors.Add("BaseUrl must use HTTPS (set RequireHttps to false to allow HTTP)");
        if (!string.IsNullOrEmpty(uri.UserInfo) || value.Contains('?') || value.Contains('#'))
            errors.Add("BaseUrl cannot contain user info, a query string or a fragment");
        if (!Ascii.IsValid(uri.Host))
            errors.Add("BaseUrl must use the ASCII (punycode) form of its host name");

        // The path is read from the text, not from Uri, which would remove '.' segments and turn '\' into '/' silently.
        var authorityStart = value.IndexOf("://", StringComparison.Ordinal) + 3;
        var pathStart = value.IndexOf('/', authorityStart);
        var rawPath = pathStart < 0 ? string.Empty : value[pathStart..];
        if (rawPath.EndsWith('/')) rawPath = rawPath[..^1];
        var segments = new List<string>();
        if (rawPath.Length > 0)
        {
            foreach (var raw in rawPath[1..].Split('/'))
            {
                if (raw.Length == 0 || raw.Contains('\\') || !StorageUrlEncoding.TryDecode(raw, out var decoded) ||
                    decoded is "." or ".." || decoded.Any(character => char.IsControl(character) || character is '/' or '\\') ||
                    StorageUrlEncoding.Encode(decoded) is null)
                {
                    errors.Add("BaseUrl path cannot contain empty segments, '.' or '..' segments, backslashes, control characters or invalid percent-encoding");
                    break;
                }
                segments.Add(decoded);
            }
        }
        if (errors.Count > 0)
            return false;
        parts = new BaseUrlParts($"{uri.Scheme}://{uri.Authority.ToLowerInvariant()}", uri.Host.ToLowerInvariant(), [.. segments]);
        return true;
    }
}
