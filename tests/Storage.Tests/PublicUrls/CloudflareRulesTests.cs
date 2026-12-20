using System.Text.Json;
using CL.Storage.Configuration;
using CL.Storage.Errors;
using CL.Storage.PublicUrls;
using Xunit;
using static Storage.Tests.PublicUrls.PublicUrlTestSupport;

namespace Storage.Tests.PublicUrls;

public sealed class CloudflareRulesTests
{
    private readonly PublicUrlClock _clock = new(Now);

    [Fact]
    public void The_fraghunt_rule_signs_the_media_prefix_with_a_placeholder()
    {
        var media = Policy(Config(baseUrl: "https://r3.fraghunt.eu", keys: [("k1", SecretA)]), _clock, "uploads");

        var rules = StorageCloudflareRules.Build(media).ValueOrThrow();

        Assert.Equal(
            "(http.host eq \"r3.fraghunt.eu\" and starts_with(http.request.uri.path, \"/uploads/\") and " +
            "not is_timed_hmac_valid_v0(\"{{secret:k1}}\", http.request.uri, 43200, http.request.timestamp.sec, 8, \"s\"))",
            rules.WafExpression);
        Assert.Equal("(http.host eq \"r3.fraghunt.eu\" and starts_with(http.request.uri.path, \"/uploads/\"))", rules.CacheRuleExpression);
        Assert.Equal(43_200, rules.Ttl);
        Assert.Equal(8, rules.SeparatorLength);
        Assert.Equal("s", rules.Flags);
        Assert.False(rules.IncludesSecrets);
        Assert.Equal(["/uploads/"], rules.ProtectedPathPrefixes);
        Assert.Equal(3, rules.CacheRuleSettings.Count);

        using var json = JsonDocument.Parse(rules.WafRuleJson);
        Assert.Equal("block", json.RootElement.GetProperty("action").GetString());
        Assert.Equal(rules.WafExpression, json.RootElement.GetProperty("expression").GetString());
        Assert.Contains("\\\"r3.fraghunt.eu\\\"", rules.WafRuleJson, StringComparison.Ordinal);
    }

    [Fact]
    public void The_secret_is_written_only_when_asked_for()
    {
        var media = Policy(Config(keys: [("k1", SecretA)]), _clock);

        var rules = StorageCloudflareRules.Build(media, new StorageCloudflareRuleOptions { IncludeSecrets = true }).ValueOrThrow();

        Assert.True(rules.IncludesSecrets);
        Assert.Contains($"is_timed_hmac_valid_v0(\"{SecretA}\"", rules.WafExpression, StringComparison.Ordinal);
        Assert.Contains(SecretA, rules.WafRuleJson, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretA, rules.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void During_a_rotation_either_key_passes()
    {
        var media = Policy(Config(keys: [("k2", SecretB), ("k1", SecretA)]), _clock);

        var expression = StorageCloudflareRules.Build(media).ValueOrThrow().WafExpression;

        // Block only when neither key validates the token.
        Assert.Contains("not is_timed_hmac_valid_v0(\"{{secret:k2}}\"", expression, StringComparison.Ordinal);
        Assert.Contains(" and not is_timed_hmac_valid_v0(\"{{secret:k1}}\"", expression, StringComparison.Ordinal);
    }

    [Fact]
    public void Signed_and_exempt_prefixes_become_path_conditions()
    {
        var config = Config(keys: [("k1", SecretA)]);
        config.Signing.SignedPrefixes = ["m", "held"];
        config.Signing.ExemptPrefixes = ["m/public", "m/caf\u00e9"];
        var media = Policy(config, _clock);

        var rules = StorageCloudflareRules.Build(media).ValueOrThrow();

        Assert.Equal(["/uploads/m/", "/uploads/held/"], rules.ProtectedPathPrefixes);
        Assert.Contains("(starts_with(http.request.uri.path, \"/uploads/m/\") or starts_with(http.request.uri.path, \"/uploads/held/\"))", rules.WafExpression, StringComparison.Ordinal);
        Assert.Contains("not starts_with(http.request.uri.path, \"/uploads/m/public/\")", rules.WafExpression, StringComparison.Ordinal);
        Assert.Contains("not starts_with(http.request.uri.path, \"/uploads/m/caf%C3%A9/\")", rules.WafExpression, StringComparison.Ordinal);
        Assert.Contains("not starts_with(http.request.uri.path, \"/uploads/m/public/\")", rules.CacheRuleExpression, StringComparison.Ordinal);
    }

    [Fact]
    public void Protecting_the_whole_host_leaves_only_the_named_paths_public()
    {
        var media = Policy(Config(baseUrl: "https://r3.fraghunt.eu", keys: [("k1", SecretA)]), _clock, "uploads");

        var rules = StorageCloudflareRules.Build(media, new StorageCloudflareRuleOptions
        {
            ProtectWholeHost = true,
            PublicPathPrefixes = ["/fraghunt/v2/"]
        }).ValueOrThrow();

        Assert.Equal(
            "(http.host eq \"r3.fraghunt.eu\" and not starts_with(http.request.uri.path, \"/fraghunt/v2/\") and " +
            "not is_timed_hmac_valid_v0(\"{{secret:k1}}\", http.request.uri, 43200, http.request.timestamp.sec, 8, \"s\"))",
            rules.WafExpression);
        Assert.Empty(rules.ProtectedPathPrefixes);
        Assert.Equal(["/fraghunt/v2/"], rules.PublicPathPrefixes);
    }

    [Fact]
    public void A_whole_host_connection_has_no_path_condition()
    {
        var media = Policy(Config(baseUrl: "https://media.example.test", keys: [("k1", SecretA)]), _clock, mountPrefix: "");
        var rules = StorageCloudflareRules.Build(media).ValueOrThrow();
        Assert.Empty(rules.ProtectedPathPrefixes);
        Assert.DoesNotContain("starts_with", rules.WafExpression, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_cloudflare_tokens_and_clean_prefixes_are_accepted()
    {
        var hmac = Policy(Config(StorageUrlSigningScheme.Hmac), _clock);
        Assert.Equal(StorageErrors.UnsupportedCode, StorageCloudflareRules.Build(hmac).Error!.Code);

        var unsigned = Policy(new StoragePublicUrlConfig { BaseUrl = "https://example.test" }, _clock);
        Assert.Equal(StorageErrors.UnsupportedCode, StorageCloudflareRules.Build(unsigned).Error!.Code);

        var media = Policy(Config(), _clock);
        foreach (var bad in new[] { "", "fraghunt/", "/fraghunt", "/a\"b/", "/a b/" })
            Assert.Equal(StorageErrors.InvalidPathCode,
                StorageCloudflareRules.Build(media, new StorageCloudflareRuleOptions { PublicPathPrefixes = [bad] }).Error!.Code);
    }

    [Fact]
    public void The_separator_follows_the_parameter_name()
    {
        var config = Config();
        config.Signing.ParameterName = "token";
        Assert.Contains(", 7, \"s\")", StorageCloudflareRules.Build(Policy(config, _clock)).ValueOrThrow().WafExpression, StringComparison.Ordinal);
    }
}
