using CL.Storage.PublicUrls;
using CodeLogic.Core.Configuration;

namespace CL.Storage.Configuration;

/// <summary>Says whether a connection's mount prefix is added to its public base URL.</summary>
public enum StoragePublicUrlPrefixMode
{
    /// <summary>
    /// For object stores (S3, Azure Blob, Google Cloud Storage, Swift), whose prefix is part of every object key,
    /// the prefix is added unless the base URL's path already ends with <c>/</c> + prefix. For path-based
    /// connections (local, FTP, SFTP, WebDAV), whose root is a server directory rather than part of a URL,
    /// nothing is added.
    /// </summary>
    Auto = 0,
    /// <summary>The connection's mount root is always added after the base URL's path.</summary>
    Always = 1,
    /// <summary>Nothing is added: the base URL already points at the connection's root.</summary>
    Never = 2
}

/// <summary>How public URLs of a connection are signed.</summary>
public enum StorageUrlSigningScheme
{
    /// <summary>Public URLs are not signed.</summary>
    None = 0,
    /// <summary>
    /// The Cloudflare timed-HMAC token checked by the WAF function <c>is_timed_hmac_valid_v0</c> with the
    /// <c>s</c> flag: <c>&lt;path&gt;?verify=&lt;timestamp&gt;-&lt;mac&gt;</c>, where the MAC is HMAC-SHA256 of the
    /// percent-encoded path followed by the 10-digit Unix timestamp, in URL-safe base64 without padding.
    /// The URL carries no key ID: every configured key is tried when verifying.
    /// </summary>
    CloudflareHmac = 1,
    /// <summary>
    /// The library's own versioned token (<c>v1</c>) for its verifiers and Cloudflare Workers: expiry and key ID in
    /// the URL, HMAC-SHA256, and optional signed extras (download name, folder scope, client address).
    /// </summary>
    Hmac = 2,
    /// <summary>
    /// An S3 query-signed GET URL (AWS Signature Version 4 query authentication), which the S3-compatible server checks
    /// itself: AWS S3, SeaweedFS, MinIO, Garage. No verifier or edge rule is needed when the base URL points at that
    /// server (directly or through a proxy that keeps the <c>Host</c> header) and the URL path is the server's path-style
    /// object path, <c>/&lt;bucket&gt;/&lt;key&gt;</c>: for example a base URL <c>https://cdn.example.com/media</c> for
    /// bucket <c>media</c>. A key's <see cref="StorageUrlSigningKeyConfig.KeyId"/> is the access key ID and its
    /// <see cref="StorageUrlSigningKeyConfig.Secret"/> the secret access key; give it read access only.
    /// <see cref="StorageUrlSigningConfig.Region"/> is the signing region. The signing time is the start of the window,
    /// so every URL signed within one window is identical. <see cref="StoragePublicUrlOptions.Binding"/> is signed into
    /// the URL as <see cref="StorageUrlSigningConfig.ParameterName"/>, giving, for example, every session its own URLs.
    /// Cloudflare R2 checks these only on its S3 API host, not on a custom domain.
    /// </summary>
    S3Query = 3
}

/// <summary>Public object URLs for one connection: a base URL and optional signed, expiring tokens.</summary>
/// <remarks>
/// Public URLs are off while <see cref="BaseUrl"/> is empty. Changing this section never reconnects the
/// connection: a live config change applies new keys and settings at once, even while the server is unreachable.
/// </remarks>
public sealed class StoragePublicUrlConfig
{
    /// <summary>
    /// Gets or sets the absolute URL that serves the connection's objects, such as <c>https://cdn.example.com</c>
    /// or <c>https://example.com/media</c>. Empty turns public URLs off.
    /// </summary>
    [ConfigField(Label = "Public base URL", InputType = ConfigInputType.Url, Group = "Public URLs", Order = 90)]
    public string? BaseUrl { get; set; }

    /// <summary>Gets or sets whether the connection's mount prefix is added to the base URL.</summary>
    [ConfigField(Label = "Append mount prefix", Group = "Public URLs", Order = 91)]
    public StoragePublicUrlPrefixMode AppendMountPrefix { get; set; } = StoragePublicUrlPrefixMode.Auto;

    /// <summary>Gets or sets whether the base URL must use HTTPS (default). Set false only for a local test host.</summary>
    [ConfigField(Label = "Require HTTPS", Group = "Public URLs", Order = 92)]
    public bool RequireHttps { get; set; } = true;

    /// <summary>Gets or sets how the URLs are signed.</summary>
    public StorageUrlSigningConfig Signing { get; set; } = new();

    /// <summary>Gets whether public URLs are configured (a base URL is set).</summary>
    internal bool IsEnabled => !string.IsNullOrWhiteSpace(BaseUrl);

    internal IEnumerable<string> GetValidationErrors(string prefix) => StoragePublicUrlValidation.Errors(this, prefix);

    /// <summary>A deep copy, secrets included (for the library's own config snapshots).</summary>
    internal StoragePublicUrlConfig Clone() => new()
    {
        BaseUrl = BaseUrl,
        AppendMountPrefix = AppendMountPrefix,
        RequireHttps = RequireHttps,
        Signing = Signing is null ? new StorageUrlSigningConfig() : new StorageUrlSigningConfig
        {
            Scheme = Signing.Scheme,
            Keys = [.. (Signing.Keys ?? []).Select(key => key is null ? null! : new StorageUrlSigningKeyConfig { KeyId = key.KeyId, Secret = key.Secret })],
            WindowSeconds = Signing.WindowSeconds,
            LifetimeSeconds = Signing.LifetimeSeconds,
            ClockSkewSeconds = Signing.ClockSkewSeconds,
            ParameterName = Signing.ParameterName,
            Region = Signing.Region,
            SignedPrefixes = [.. Signing.SignedPrefixes ?? []],
            ExemptPrefixes = [.. Signing.ExemptPrefixes ?? []]
        }
    };

    /// <summary>Describes the settings without any secret.</summary>
    /// <returns>The base URL, the scheme, and the key IDs.</returns>
    public override string ToString() =>
        $"PublicUrl {{ BaseUrl = {BaseUrl}, AppendMountPrefix = {AppendMountPrefix}, RequireHttps = {RequireHttps}, Signing = {Signing} }}";
}

/// <summary>Signing settings for public URLs.</summary>
public sealed class StorageUrlSigningConfig
{
    /// <summary>The default name of the token query parameter.</summary>
    public const string DefaultParameterName = "verify";

    /// <summary>Gets or sets the signing scheme; <see cref="StorageUrlSigningScheme.None"/> leaves every URL unsigned.</summary>
    [ConfigField(Label = "Signing scheme", Group = "Public URLs", Order = 93)]
    public StorageUrlSigningScheme Scheme { get; set; } = StorageUrlSigningScheme.None;

    /// <summary>
    /// Gets or sets the signing keys. The first key signs; every key verifies, so a new key goes first and the old one
    /// stays listed until the links it signed have expired.
    /// </summary>
    public List<StorageUrlSigningKeyConfig> Keys { get; set; } = [];

    /// <summary>
    /// Gets or sets the length of one signing window, in seconds. Every URL signed within one window is identical (its
    /// timestamp is the start of the window), so browsers, the CDN and output caches keep hitting. Default one hour.
    /// </summary>
    [ConfigField(Label = "Window (s)", Min = 1, Group = "Public URLs", Order = 94)]
    public int WindowSeconds { get; set; } = 3_600;

    /// <summary>
    /// Gets or sets how long a link is valid from the start of its window, in seconds: at least
    /// <see cref="WindowSeconds"/> plus five minutes, so a link handed out at the end of a window still has that
    /// long, and at most seven days. For the Cloudflare WAF rule this is its <c>ttl</c>. Default two hours.
    /// </summary>
    [ConfigField(Label = "Lifetime (s)", Min = 1, Group = "Public URLs", Order = 95)]
    public int LifetimeSeconds { get; set; } = 7_200;

    /// <summary>
    /// Gets or sets how far this host's clock may differ from the signer's, in seconds, when the library verifies
    /// a token (0 to 900). The Cloudflare edge applies no tolerance of its own. Default 60.
    /// </summary>
    [ConfigField(Label = "Clock skew (s)", Min = 0, Max = 900, Group = "Public URLs", Order = 96)]
    public int ClockSkewSeconds { get; set; } = 60;

    /// <summary>
    /// Gets or sets the name of the token query parameter: ASCII letters, digits, <c>-</c> and <c>_</c>, at most 32
    /// characters. It is always the last parameter. Default <c>verify</c>.
    /// </summary>
    [ConfigField(Label = "Token parameter", Group = "Public URLs", Order = 97)]
    public string ParameterName { get; set; } = DefaultParameterName;

    /// <summary>
    /// Gets or sets the signing region of the <see cref="StorageUrlSigningScheme.S3Query"/> scheme: the region the S3
    /// server expects (<c>us-east-1</c> for most self-hosted servers). Other schemes ignore it.
    /// </summary>
    [ConfigField(Label = "S3 signing region", Group = "Public URLs", Order = 98)]
    public string Region { get; set; } = "us-east-1";

    /// <summary>
    /// Gets or sets connection-relative path prefixes whose URLs are signed; empty signs every path. A prefix covers
    /// itself and everything below it (<c>uploads/m</c> covers <c>uploads/m/a.webp</c>, not <c>uploads/media</c>).
    /// </summary>
    public List<string> SignedPrefixes { get; set; } = [];

    /// <summary>
    /// Gets or sets connection-relative path prefixes that stay unsigned even inside a signed prefix.
    /// </summary>
    public List<string> ExemptPrefixes { get; set; } = [];

    /// <summary>Describes the settings without any secret.</summary>
    /// <returns>The scheme, the timings, and the key IDs.</returns>
    public override string ToString() =>
        $"Signing {{ Scheme = {Scheme}, Keys = [{string.Join(", ", (Keys ?? []).Select(key => key?.KeyId))}], " +
        $"WindowSeconds = {WindowSeconds}, LifetimeSeconds = {LifetimeSeconds}, ClockSkewSeconds = {ClockSkewSeconds}, " +
        $"ParameterName = {ParameterName}, Region = {Region} }}";
}

/// <summary>One signing key: an ID and a secret of at least 32 bytes.</summary>
/// <remarks>
/// The secret is used as UTF-8 text, exactly as it is pasted into a Cloudflare WAF rule or a Worker secret.
/// It can arrive only through a CodeLogic runtime override (an environment variable or a vault), so it never has
/// to be written to disk. <see cref="ToString"/> never includes it.
/// </remarks>
public sealed class StorageUrlSigningKeyConfig
{
    /// <summary>
    /// Gets or sets the key ID: ASCII letters, digits, <c>.</c>, <c>-</c> and <c>_</c>, at most 32 characters.
    /// <see cref="StorageUrlSigningScheme.Hmac"/> URLs carry it; Cloudflare tokens do not.
    /// </summary>
    [ConfigField(Label = "Key ID", Group = "Public URLs", Order = 98)]
    public string KeyId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the secret: at least 32 bytes of UTF-8 text with no control characters, <c>"</c> or <c>\</c>
    /// (so it can be pasted into a rule expression as is). Generate it randomly, e.g. 32 random bytes as base64url.
    /// </summary>
    [ConfigField(Label = "Secret", Secret = true, InputType = ConfigInputType.Password, Group = "Public URLs", Order = 99)]
    public string Secret { get; set; } = string.Empty;

    /// <summary>Describes the key without its secret.</summary>
    /// <returns>The key ID.</returns>
    public override string ToString() => $"SigningKey {{ KeyId = {KeyId}, Secret = (redacted) }}";
}
