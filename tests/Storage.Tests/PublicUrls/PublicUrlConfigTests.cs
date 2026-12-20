using System.Text.Json;
using CL.Storage.Configuration;
using CL.Storage.Errors;
using CL.Storage.PublicUrls;
using Xunit;
using static Storage.Tests.PublicUrls.PublicUrlTestSupport;

namespace Storage.Tests.PublicUrls;

public sealed class PublicUrlConfigTests
{
    private static string[] Errors(StoragePublicUrlConfig config) =>
        [.. new S3ConnectionConfig { Bucket = "media", PublicUrl = config }.Validate().Errors];

    [Fact]
    public void Defaults_are_valid_and_off()
    {
        Assert.True(new S3ConnectionConfig { Bucket = "media" }.Validate().IsValid);
        Assert.True(new LocalConnectionConfig { RootPath = Path.GetTempPath() }.Validate().IsValid);
        Assert.True(new StoragePublicUrlConfig().GetValidationErrors("").ToArray() is []);
        Assert.Equal(StorageErrors.UnsupportedCode, StoragePublicUrlPolicy.Create(new StoragePublicUrlConfig()).Error!.Code);
        Assert.Empty(Errors(Config()));
        Assert.Empty(Errors(Config(StorageUrlSigningScheme.Hmac)));
    }

    public static TheoryData<string, Action<StoragePublicUrlConfig>, string> Cases() => new()
    {
        { "no base url", c => c.BaseUrl = null, "PublicUrl.BaseUrl is required when Signing.Scheme is CloudflareHmac" },
        { "relative", c => c.BaseUrl = "/media", "PublicUrl.BaseUrl must be an absolute HTTP(S) URL" },
        { "ftp", c => c.BaseUrl = "ftp://example.test", "PublicUrl.BaseUrl must be an absolute HTTP(S) URL" },
        { "http", c => c.BaseUrl = "http://example.test", "PublicUrl.BaseUrl must use HTTPS (set RequireHttps to false to allow HTTP)" },
        { "query", c => c.BaseUrl = "https://example.test/?a=1", "PublicUrl.BaseUrl cannot contain user info, a query string or a fragment" },
        { "fragment", c => c.BaseUrl = "https://example.test/#x", "PublicUrl.BaseUrl cannot contain user info, a query string or a fragment" },
        { "user info", c => c.BaseUrl = "https://user:pass@example.test", "PublicUrl.BaseUrl cannot contain user info, a query string or a fragment" },
        { "unicode host", c => c.BaseUrl = "https://b\u00fccher.example", "PublicUrl.BaseUrl must use the ASCII (punycode) form of its host name" },
        { "double slash", c => c.BaseUrl = "https://example.test/a//b", "PublicUrl.BaseUrl path cannot contain empty segments" },
        { "dot segment", c => c.BaseUrl = "https://example.test/a/../b", "PublicUrl.BaseUrl path cannot contain empty segments" },
        { "backslash", c => c.BaseUrl = "https://example.test/a\\b", "PublicUrl.BaseUrl path cannot contain empty segments" },
        { "bad escape", c => c.BaseUrl = "https://example.test/a%zz", "PublicUrl.BaseUrl path cannot contain empty segments" },
        { "no keys", c => c.Signing.Keys = [], "PublicUrl.Signing.Keys needs at least one key when Scheme is CloudflareHmac" },
        { "null key", c => c.Signing.Keys = [null!], "PublicUrl.Signing.Keys[0] is required" },
        { "bad key id", c => c.Signing.Keys[0].KeyId = "k 1", "PublicUrl.Signing.Keys[0].KeyId must be 1 to 32 ASCII letters, digits, '.', '-' or '_'" },
        { "long key id", c => c.Signing.Keys[0].KeyId = new string('k', 33), "PublicUrl.Signing.Keys[0].KeyId must be 1 to 32" },
        { "duplicate key id", c => c.Signing.Keys.Add(new StorageUrlSigningKeyConfig { KeyId = "k1", Secret = SecretB }), "PublicUrl.Signing.Keys[1] ('k1'): the key ID is listed more than once" },
        { "short secret", c => c.Signing.Keys[0].Secret = new string('s', 31), "PublicUrl.Signing.Keys[0] ('k1'): Secret must be at least 32 bytes" },
        { "empty secret", c => c.Signing.Keys[0].Secret = "", "PublicUrl.Signing.Keys[0] ('k1'): Secret must be at least 32 bytes" },
        { "quote in secret", c => c.Signing.Keys[0].Secret = SecretA + "\"", "PublicUrl.Signing.Keys[0] ('k1'): Secret cannot contain control characters, '\"' or '\\'" },
        { "control in secret", c => c.Signing.Keys[0].Secret = SecretA + "\n", "PublicUrl.Signing.Keys[0] ('k1'): Secret cannot contain control characters" },
        { "zero window", c => c.Signing.WindowSeconds = 0, "PublicUrl.Signing.WindowSeconds must be at least 1" },
        { "short lifetime", c => c.Signing.LifetimeSeconds = 21_600 + 299, "PublicUrl.Signing.LifetimeSeconds must be at least WindowSeconds + 300" },
        { "long lifetime", c => { c.Signing.WindowSeconds = 3_600; c.Signing.LifetimeSeconds = 604_801; }, "PublicUrl.Signing.LifetimeSeconds cannot exceed 604800 (seven days)" },
        { "negative skew", c => c.Signing.ClockSkewSeconds = -1, "PublicUrl.Signing.ClockSkewSeconds must be between 0 and 900" },
        { "large skew", c => c.Signing.ClockSkewSeconds = 901, "PublicUrl.Signing.ClockSkewSeconds must be between 0 and 900" },
        { "empty parameter", c => c.Signing.ParameterName = "", "PublicUrl.Signing.ParameterName must be 1 to 32 ASCII letters, digits, '-' or '_'" },
        { "unsafe parameter", c => c.Signing.ParameterName = "ver&ify", "PublicUrl.Signing.ParameterName must be 1 to 32" },
        { "hmac parameter clash", c => { c.Signing.Scheme = StorageUrlSigningScheme.Hmac; c.Signing.ParameterName = "exp"; }, "PublicUrl.Signing.ParameterName cannot be one of the Hmac token's own parameters" },
        { "bad signed prefix", c => c.Signing.SignedPrefixes = ["a//b"], "PublicUrl.Signing.SignedPrefixes[0] is invalid: the path contains an empty segment ('//')" },
        { "empty signed prefix", c => c.Signing.SignedPrefixes = ["/"], "PublicUrl.Signing.SignedPrefixes[0] is invalid: the path is empty" },
        { "bad exempt prefix", c => c.Signing.ExemptPrefixes = ["a/../b"], "PublicUrl.Signing.ExemptPrefixes[0] is invalid: the path contains a '.' or '..' segment" },
        { "backslash prefix", c => c.Signing.ExemptPrefixes = ["a\\b"], "PublicUrl.Signing.ExemptPrefixes[0] is invalid: the path contains a backslash" },
        { "unknown mode", c => c.AppendMountPrefix = (StoragePublicUrlPrefixMode)9, "PublicUrl.AppendMountPrefix must be Auto, Always or Never" },
        { "unknown scheme", c => c.Signing.Scheme = (StorageUrlSigningScheme)9, "PublicUrl.Signing.Scheme must be None, CloudflareHmac, Hmac or S3Query" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_validation_error(string name, Action<StoragePublicUrlConfig> change, string expected)
    {
        var config = Config();
        change(config);

        var errors = Errors(config);

        Assert.True(errors.Any(error => error.StartsWith(expected, StringComparison.Ordinal)),
            $"{name}: expected '{expected}' in [{string.Join(" | ", errors)}]");
        var created = StoragePublicUrlPolicy.Create(config);
        Assert.True(created.IsFailure, name);
    }

    [Fact]
    public void Http_is_allowed_only_when_https_is_not_required()
    {
        var config = Config(baseUrl: "http://localhost:5000/media");
        Assert.NotEmpty(Errors(config));
        config.RequireHttps = false;
        Assert.Empty(Errors(config));
        Assert.Equal("http://localhost:5000/media/uploads/a.txt",
            StoragePublicUrlPolicy.Create(config, "uploads").ValueOrThrow().GetCanonicalUrl("a.txt").ValueOrThrow());
    }

    [Fact]
    public void Keys_are_not_required_while_signing_is_off()
    {
        var config = new StoragePublicUrlConfig { BaseUrl = "https://example.test" };
        Assert.Empty(Errors(config));
    }

    [Fact]
    public void Local_connections_validate_their_public_urls()
    {
        var local = new LocalConnectionConfig { RootPath = Path.GetTempPath(), PublicUrl = Config() };
        local.PublicUrl.Signing.Keys[0].Secret = "short";
        Assert.Contains(local.Validate().Errors, error => error.StartsWith("PublicUrl.Signing.Keys[0] ('k1'): Secret must be", StringComparison.Ordinal));
    }

    // ── Secrets never leave ───────────────────────────────────────────────

    [Fact]
    public void Secrets_are_not_in_any_description()
    {
        var config = Config(keys: [("k2", SecretB), ("k1", SecretA)]);
        var policy = StoragePublicUrlPolicy.Create(config, "uploads").ValueOrThrow();
        string[] texts =
        [
            config.ToString(),
            config.Signing.ToString(),
            config.Signing.Keys[0].ToString(),
            policy.ToString(),
            policy.Info.ToString(),
            JsonSerializer.Serialize(policy.Info),
            new S3ConnectionConfig { Bucket = "b", PublicUrl = config }.ToString()!,
            StorageCloudflareRules.Build(policy).ValueOrThrow().ToString(),
            StorageCloudflareRules.Build(policy).ValueOrThrow().WafExpression,
            StorageCloudflareRules.Build(policy).ValueOrThrow().WafRuleJson,
            StorageCloudflareRules.Build(policy, new StorageCloudflareRuleOptions { IncludeSecrets = true }).ValueOrThrow().ToString(),
        ];
        foreach (var text in texts)
        {
            Assert.DoesNotContain(SecretA, text, StringComparison.Ordinal);
            Assert.DoesNotContain(SecretB, text, StringComparison.Ordinal);
        }
        Assert.Contains("k2", config.Signing.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_messages_never_echo_a_secret()
    {
        // Secrets that fail each rule: too short, a quote, a control character.
        string[] secrets = ["short-but-secret-value", SecretA + "\"", SecretA + "\u0007"];
        foreach (var secret in secrets)
        {
            var config = Config(keys: [("k1", secret)]);
            var created = StoragePublicUrlPolicy.Create(config);
            var text = string.Join("\n", Errors(config)) + created.Error;
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(secret.Trim('"', '\u0007'), text, StringComparison.Ordinal);
        }
    }
}
