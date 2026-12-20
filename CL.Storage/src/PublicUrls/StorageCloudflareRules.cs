using System.Globalization;
using System.Text;
using System.Text.Json;
using CL.Storage.Abstractions;
using CL.Storage.Configuration;
using CL.Storage.Errors;
using CL.Storage.Registry;
using CodeLogic.Core.Results;

namespace CL.Storage.PublicUrls;

/// <summary>Options for <see cref="StorageCloudflareRules.Build"/>.</summary>
public sealed record StorageCloudflareRuleOptions
{
    /// <summary>
    /// Gets whether the real secrets are written into the WAF expression. Off by default: each key appears as
    /// <c>{{secret:&lt;keyId&gt;}}</c>, to be replaced when the rule is pasted into the dashboard.
    /// </summary>
    public bool IncludeSecrets { get; init; }

    /// <summary>
    /// Gets whether the rule protects the whole host instead of only the signed prefixes: every path needs a token
    /// except the exempt prefixes and <see cref="PublicPathPrefixes"/>. Stricter (fail closed): a path spelled so it
    /// misses a prefix match is refused rather than served.
    /// </summary>
    public bool ProtectWholeHost { get; init; }

    /// <summary>
    /// Gets URL path prefixes on the same host that stay public with <see cref="ProtectWholeHost"/>, such as the theme
    /// assets of another connection (<c>/fraghunt/v2/</c>). Percent-encoded, starting and ending with <c>/</c>.
    /// </summary>
    public IReadOnlyList<string> PublicPathPrefixes { get; init; } = [];

    /// <summary>Gets the description used in the API JSON; one naming the host is used when omitted.</summary>
    public string? Description { get; init; }
}

/// <summary>
/// Cloudflare settings that enforce a connection's <see cref="StorageUrlSigningScheme.CloudflareHmac"/> tokens at the edge.
/// </summary>
/// <param name="Host">The host the rules match.</param>
/// <param name="ProtectedPathPrefixes">URL path prefixes that need a token (empty with <see cref="StorageCloudflareRuleOptions.ProtectWholeHost"/>).</param>
/// <param name="PublicPathPrefixes">URL path prefixes left out of the check.</param>
/// <param name="Ttl">The token lifetime in seconds: the WAF function's <c>ttl</c>.</param>
/// <param name="SeparatorLength">The length of <c>?verify=</c>: the WAF function's separator length.</param>
/// <param name="Flags">The WAF function's flags: <c>s</c> (URL-safe base64 without padding).</param>
/// <param name="WafExpression">The custom rule expression; the rule's action is Block.</param>
/// <param name="WafRuleJson">The custom rule as a Rulesets API body (phase <c>http_request_firewall_custom</c>).</param>
/// <param name="CacheRuleExpression">The Cache Rule expression: the signed paths.</param>
/// <param name="CacheRuleSettings">The Cache Rule settings to choose in the dashboard, in order.</param>
/// <param name="IncludesSecrets">Whether <paramref name="WafExpression"/> and <paramref name="WafRuleJson"/> contain secrets.</param>
public sealed record StorageCloudflareRuleSet(
    string Host,
    IReadOnlyList<string> ProtectedPathPrefixes,
    IReadOnlyList<string> PublicPathPrefixes,
    int Ttl,
    int SeparatorLength,
    string Flags,
    string WafExpression,
    string WafRuleJson,
    string CacheRuleExpression,
    IReadOnlyList<string> CacheRuleSettings,
    bool IncludesSecrets)
{
    /// <summary>Describes the rule set; the expression is left out when it contains secrets.</summary>
    /// <returns>A description.</returns>
    public override string ToString() =>
        $"StorageCloudflareRuleSet {{ Host = {Host}, Ttl = {Ttl}, ProtectedPathPrefixes = [{string.Join(", ", ProtectedPathPrefixes)}], " +
        $"WafExpression = {(IncludesSecrets ? "(contains secrets)" : WafExpression)} }}";
}

/// <summary>
/// Builds the Cloudflare WAF custom rule (<c>is_timed_hmac_valid_v0</c>, Pro plan and up) and the matching Cache
/// Rule for a connection signed with <see cref="StorageUrlSigningScheme.CloudflareHmac"/>.
/// </summary>
/// <remarks>
/// <para>
/// The rule blocks a request to a signed path unless one of the connection's keys validates its token, so during a
/// rotation both keys are accepted. Paths are matched in the encoding the library signs; keep Cloudflare's URL
/// normalization on (the default), so a path spelled differently is compared in its normalized form.
/// </para>
/// <para>
/// Ignoring the query string in the cache key needs a plan that offers that Cache Rule setting. Without it each
/// window's URL is its own cache entry; because every URL in a window is identical, the cache still hits.
/// </para>
/// </remarks>
public static class StorageCloudflareRules
{
    /// <summary>The placeholder written for a key's secret: <c>{{secret:&lt;keyId&gt;}}</c>.</summary>
    /// <param name="keyId">The key ID.</param>
    /// <returns>The placeholder.</returns>
    public static string SecretPlaceholder(string keyId) => $"{{{{secret:{keyId}}}}}";

    /// <summary>Builds the rules for a connection's public URLs.</summary>
    /// <param name="publicUrls">The connection (from <see cref="StorageLibrary.GetPublicUrls"/>) or a <see cref="StoragePublicUrlPolicy"/>.</param>
    /// <param name="options">Whether to include secrets, and the coverage.</param>
    /// <returns>The rules, or <c>storage.unsupported</c> unless the connection uses <see cref="StorageUrlSigningScheme.CloudflareHmac"/>.</returns>
    public static Result<StorageCloudflareRuleSet> Build(IStoragePublicUrlService publicUrls, StorageCloudflareRuleOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(publicUrls);
        options ??= new StorageCloudflareRuleOptions();
        var policy = publicUrls switch
        {
            StoragePublicUrlPolicy direct => direct,
            StorageServiceProxy proxy => proxy.CurrentPublicUrlPolicy,
            _ => null
        };
        if (policy is null)
            return Result<StorageCloudflareRuleSet>.Failure(StorageErrors.Unsupported(
                "Cloudflare rules can be built only for a connection with PublicUrl settings."));
        if (policy.Info.Scheme != StorageUrlSigningScheme.CloudflareHmac)
            return Result<StorageCloudflareRuleSet>.Failure(StorageErrors.Unsupported(
                $"The Cloudflare WAF function checks only CloudflareHmac tokens; this connection uses {policy.Info.Scheme}. Use the Worker sample for Hmac tokens."));
        foreach (var prefix in options.PublicPathPrefixes)
        {
            if (string.IsNullOrEmpty(prefix) || !prefix.StartsWith('/') || !prefix.EndsWith('/') ||
                prefix.Any(character => char.IsControl(character) || character is '"' or '\\' or ' '))
                return Result<StorageCloudflareRuleSet>.Failure(StorageErrors.InvalidPath(
                    "Each public path prefix must be a percent-encoded URL path starting and ending with '/'."));
        }

        var host = policy.Info.Host;
        var ttl = (int)policy.LifetimeSeconds;
        var separator = policy.ParameterName.Length + 2;
        var protectedPrefixes = options.ProtectWholeHost ? [] : policy.SignedUrlPrefixes;
        IReadOnlyList<string> publicPrefixes = [.. policy.ExemptUrlPrefixes, .. options.PublicPathPrefixes];
        // The connection root of a whole-host connection is "/": no path condition at all.
        protectedPrefixes = [.. protectedPrefixes.Where(prefix => prefix != "/")];

        var conditions = new List<string> { $"http.host eq {Literal(host)}" };
        if (protectedPrefixes.Count == 1)
            conditions.Add(StartsWith(protectedPrefixes[0]));
        else if (protectedPrefixes.Count > 1)
            conditions.Add("(" + string.Join(" or ", protectedPrefixes.Select(StartsWith)) + ")");
        foreach (var prefix in publicPrefixes)
            conditions.Add("not " + StartsWith(prefix));
        var cacheConditions = conditions.ToList();
        foreach (var key in policy.Keys)
        {
            var secret = options.IncludeSecrets ? key.SecretText : SecretPlaceholder(key.Id);
            conditions.Add(
                $"not is_timed_hmac_valid_v0({Literal(secret)}, http.request.uri, {ttl.ToString(CultureInfo.InvariantCulture)}, " +
                $"http.request.timestamp.sec, {separator.ToString(CultureInfo.InvariantCulture)}, \"s\")");
        }
        var expression = "(" + string.Join(" and ", conditions) + ")";
        var cacheExpression = "(" + string.Join(" and ", cacheConditions) + ")";

        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["description"] = options.Description ?? $"CL.Storage signed URLs on {host}{policy.UrlPathPrefix}",
            ["expression"] = expression,
            ["action"] = "block",
            ["enabled"] = true
        }, IndentedJson);

        return Result<StorageCloudflareRuleSet>.Success(new StorageCloudflareRuleSet(
            host,
            protectedPrefixes,
            publicPrefixes,
            ttl,
            separator,
            "s",
            expression,
            json,
            cacheExpression,
            [
                "Cache eligibility: Eligible for cache",
                "Cache key > Query string: Ignore query string, where the plan offers it (otherwise leave the query string in the key: every URL in a window is identical, so the cache still hits once per object per window)",
                "Edge TTL: as long as the objects never change in place (the WAF rule runs before the cache, so a cached object is still only served with a valid token)"
            ],
            options.IncludeSecrets));
    }

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        // Quotes as \" rather than \u0022, so the expression stays readable when pasted.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string StartsWith(string prefix) => $"starts_with(http.request.uri.path, {Literal(prefix)})";

    /// <summary>A rules-language string literal. Hosts, encoded paths and validated secrets hold no quote or backslash.</summary>
    private static string Literal(string value)
    {
        var builder = new StringBuilder(value.Length + 2).Append('"');
        foreach (var character in value)
        {
            if (character is '"' or '\\') builder.Append('\\');
            builder.Append(character);
        }
        return builder.Append('"').ToString();
    }
}
