using System.Net;
using CL.Storage.Configuration;
using CL.Storage.Errors;
using CL.Storage.Models;
using CL.Storage.PublicUrls;
using Xunit;
using static Storage.Tests.PublicUrls.PublicUrlTestSupport;
using V = CL.Storage.Models.StoragePublicUrlVerification;

namespace Storage.Tests.PublicUrls;

public sealed class PublicUrlSigningTests
{
    private const long WindowStart = 1_798_761_600;
    private const long ExpiresAt = WindowStart + 43_200;
    private const string Object = "m/0b3c2a1e.webp";

    private readonly PublicUrlClock _clock = new(Now);

    private StoragePublicUrlPolicy Cloudflare(Action<StoragePublicUrlConfig>? change = null, params (string, string)[] keys)
    {
        var config = Config(StorageUrlSigningScheme.CloudflareHmac, keys: keys);
        change?.Invoke(config);
        return Policy(config, _clock);
    }

    private StoragePublicUrlPolicy Hmac(Action<StoragePublicUrlConfig>? change = null, params (string, string)[] keys)
    {
        var config = Config(StorageUrlSigningScheme.Hmac, keys: keys);
        change?.Invoke(config);
        return Policy(config, _clock);
    }

    private static DateTimeOffset At(long unixSeconds) => DateTimeOffset.FromUnixTimeSeconds(unixSeconds);

    // ── Window determinism ────────────────────────────────────────────────

    [Fact]
    public void Every_url_signed_in_one_window_is_identical()
    {
        var policy = Cloudflare();
        var first = policy.GetPublicUrl(Object).ValueOrThrow();
        _clock.Now = At(WindowStart + 21_599);
        var last = policy.GetPublicUrl(Object).ValueOrThrow();

        Assert.Equal(first.Url, last.Url);
        Assert.Contains($"?verify={WindowStart}-", first.Url, StringComparison.Ordinal);
        Assert.Equal(At(ExpiresAt), first.ExpiresAt);
    }

    [Fact]
    public void The_next_window_starts_a_new_url()
    {
        var policy = Cloudflare();
        _clock.Now = At(WindowStart - 1);
        var before = policy.GetPublicUrl(Object).ValueOrThrow();
        _clock.Now = At(WindowStart);
        var after = policy.GetPublicUrl(Object).ValueOrThrow();

        Assert.NotEqual(before.Url, after.Url);
        Assert.Contains($"?verify={WindowStart - 21_600}-", before.Url, StringComparison.Ordinal);
        Assert.Equal(At(ExpiresAt), after.ExpiresAt);
        Assert.Equal(At(ExpiresAt - 21_600), before.ExpiresAt);
    }

    [Fact]
    public void A_link_handed_out_at_the_end_of_a_window_keeps_lifetime_minus_window()
    {
        var policy = Cloudflare();
        _clock.Now = At(WindowStart + 21_599);
        var url = policy.GetPublicUrl(Object).ValueOrThrow();
        Assert.Equal(TimeSpan.FromSeconds(43_200 - 21_599), url.ExpiresAt!.Value - _clock.Now);
    }

    [Fact]
    public void A_batch_uses_one_clock_reading_and_fails_paths_on_their_own()
    {
        var policy = Cloudflare();
        var results = policy.GetPublicUrls(["m/a.webp", "a//b", "m/b.webp"]);

        Assert.Equal(3, results.Count);
        Assert.Equal(policy.GetPublicUrl("m/a.webp").ValueOrThrow().Url, results[0].ValueOrThrow().Url);
        Assert.Equal(StorageErrors.InvalidPathCode, results[1].Error!.Code);
        Assert.Equal(policy.GetPublicUrl("m/b.webp").ValueOrThrow().Url, results[2].ValueOrThrow().Url);
    }

    // ── Expiry and clock skew ─────────────────────────────────────────────

    [Theory]
    [InlineData(StorageUrlSigningScheme.CloudflareHmac)]
    [InlineData(StorageUrlSigningScheme.Hmac)]
    public void Expiry_and_skew_boundaries(StorageUrlSigningScheme scheme)
    {
        var policy = scheme == StorageUrlSigningScheme.Hmac ? Hmac() : Cloudflare();
        var target = Target(policy.GetPublicUrl(Object));

        Assert.IsType<V.Valid>(policy.Verify(target, At(ExpiresAt + 59)));
        Assert.Equal(At(ExpiresAt), Assert.IsType<V.Expired>(policy.Verify(target, At(ExpiresAt + 60))).ExpiresAt);
        Assert.IsType<V.Valid>(policy.Verify(target, At(WindowStart - 60)));
        Assert.Equal(At(WindowStart), Assert.IsType<V.NotYetValid>(policy.Verify(target, At(WindowStart - 61))).ValidFrom);
    }

    [Fact]
    public void Without_skew_a_token_expires_at_its_exact_second()
    {
        var policy = Cloudflare(config => config.Signing.ClockSkewSeconds = 0);
        var target = Target(policy.GetPublicUrl(Object));

        Assert.Equal(At(ExpiresAt), Assert.IsType<V.Valid>(policy.Verify(target, At(ExpiresAt - 1))).ExpiresAt);
        Assert.IsType<V.Expired>(policy.Verify(target, At(ExpiresAt)));
        Assert.IsType<V.NotYetValid>(policy.Verify(target, At(WindowStart - 1)));
    }

    [Fact]
    public void Verify_uses_the_policy_clock_by_default()
    {
        var policy = Cloudflare();
        var target = Target(policy.GetPublicUrl(Object));
        Assert.IsType<V.Valid>(policy.Verify(target));
        _clock.Now = At(ExpiresAt + 60);
        Assert.IsType<V.Expired>(policy.Verify(target));
    }

    // ── Tampering ─────────────────────────────────────────────────────────

    [Fact]
    public void Cloudflare_tampering_is_refused()
    {
        var policy = Cloudflare();
        var target = Target(policy.GetPublicUrl(Object));
        var token = target[(target.IndexOf("?verify=", StringComparison.Ordinal) + 8)..];
        var mac = token[11..];

        Assert.IsType<V.BadSignature>(policy.Verify(target.Replace("0b3c2a1e", "0b3c2a1f", StringComparison.Ordinal)));
        Assert.IsType<V.BadSignature>(policy.Verify(target.Replace($"{WindowStart}-", $"{WindowStart + 21_600}-", StringComparison.Ordinal)));
        var flipped = mac[..20] + (mac[20] == 'A' ? 'B' : 'A') + mac[21..];
        Assert.IsType<V.BadSignature>(policy.Verify(target.Replace(mac, flipped, StringComparison.Ordinal)));
        // A parameter after the token, a second token, one in front of it.
        Assert.IsType<V.Malformed>(policy.Verify(target + "&x=1"));
        Assert.IsType<V.Malformed>(policy.Verify(target + "&verify=" + token));
        Assert.IsType<V.BadSignature>(policy.Verify(target.Replace("?verify=", "?x=1&verify=", StringComparison.Ordinal)));
        // No token, an empty query, an empty value, a truncated MAC.
        Assert.IsType<V.Missing>(policy.Verify("/uploads/" + Object));
        Assert.IsType<V.Missing>(policy.Verify("/uploads/" + Object + "?"));
        Assert.IsType<V.Missing>(policy.Verify("/uploads/" + Object + "?other=1"));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/" + Object + "?verify="));
        Assert.IsType<V.Malformed>(policy.Verify(target[..^1]));
        Assert.IsType<V.Malformed>(policy.Verify(target.Replace($"{WindowStart}-", $"0{WindowStart}-", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_non_canonical_mac_encoding_is_refused()
    {
        var policy = Cloudflare();
        var target = Target(policy.GetPublicUrl(Object));
        // The last of 43 base64 characters carries two unused bits; another character with the same six-bit prefix
        // decodes to the same bytes but is not what was issued.
        var last = target[^1];
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        var index = alphabet.IndexOf(last);
        var sibling = alphabet[(index & ~3) | ((index + 1) & 3)];
        Assert.IsType<V.Malformed>(policy.Verify(target[..^1] + sibling));
    }

    [Fact]
    public void Hmac_tampering_is_refused()
    {
        var policy = Hmac(keys: [("k1", SecretA), ("k2", SecretB)]);
        var target = Target(policy.GetPublicUrl(Object, new StoragePublicUrlOptions { DownloadName = "clip.webp" }));

        Assert.IsType<V.Valid>(policy.Verify(target));
        Assert.IsType<V.BadSignature>(policy.Verify(target.Replace("0b3c2a1e", "0b3c2a1f", StringComparison.Ordinal)));
        Assert.IsType<V.BadSignature>(policy.Verify(target.Replace($"exp={ExpiresAt}", $"exp={ExpiresAt + 3_600}", StringComparison.Ordinal)));
        Assert.IsType<V.BadSignature>(policy.Verify(target.Replace("kid=k1", "kid=k2", StringComparison.Ordinal)));
        Assert.IsType<V.BadSignature>(policy.Verify(target.Replace("dl=clip.webp", "dl=other.webp", StringComparison.Ordinal)));
        Assert.IsType<V.BadSignature>(policy.Verify(target.Replace("&dl=clip.webp", "", StringComparison.Ordinal)));
        // Reordered parameters are a different signed text.
        Assert.IsType<V.BadSignature>(policy.Verify(target.Replace($"exp={ExpiresAt}&kid=k1", $"kid=k1&exp={ExpiresAt}", StringComparison.Ordinal)));
        Assert.IsType<V.UnknownKey>(policy.Verify(target.Replace("kid=k1", "kid=k9", StringComparison.Ordinal)));
        Assert.IsType<V.Malformed>(policy.Verify(target.Replace("&kid=k1", "&kid=k1&x=1", StringComparison.Ordinal)));
        Assert.IsType<V.Malformed>(policy.Verify(target.Replace("&kid=k1", "&kid=k1&kid=k1", StringComparison.Ordinal)));
        Assert.IsType<V.Malformed>(policy.Verify(target.Replace("&kid=k1", "", StringComparison.Ordinal)));
        Assert.IsType<V.Malformed>(policy.Verify(target.Replace("verify=v1.", "verify=v2.", StringComparison.Ordinal)));
        Assert.IsType<V.Malformed>(policy.Verify(target + "&x=1"));
        Assert.IsType<V.Malformed>(policy.Verify(target.Replace("dl=clip.webp", "dl=%zz", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_client_bound_token_needs_the_same_address()
    {
        var policy = Hmac();
        var address = IPAddress.Parse("203.0.113.7");
        var target = Target(policy.GetPublicUrl(Object, new StoragePublicUrlOptions { ClientAddress = address }));

        Assert.IsType<V.Valid>(policy.Verify(target, clientAddress: address));
        Assert.IsType<V.Valid>(policy.Verify(target, clientAddress: address.MapToIPv6()));
        Assert.IsType<V.BadSignature>(policy.Verify(target, clientAddress: IPAddress.Parse("203.0.113.8")));
        Assert.IsType<V.Malformed>(policy.Verify(target));
        Assert.IsType<V.BadSignature>(policy.Verify(target.Replace("&ip=1", "", StringComparison.Ordinal), clientAddress: address));
    }

    [Fact]
    public void A_folder_token_covers_its_folder_only()
    {
        var policy = Hmac();
        var url = policy.GetPublicUrl("videos/abc/seg-001.ts", new StoragePublicUrlOptions { ScopePath = "videos/abc" }).ValueOrThrow();
        var target = Target(url.Url);
        var query = target[target.IndexOf('?')..];

        var valid = Assert.IsType<V.Valid>(policy.Verify("/uploads/videos/abc/seg-002.ts" + query));
        Assert.Equal("videos/abc/seg-002.ts", valid.Path);
        Assert.Equal("videos/abc", valid.ScopePath);
        Assert.IsType<V.Valid>(policy.Verify("/uploads/videos/abc/sub/deeper.ts" + query));
        Assert.IsType<V.BadSignature>(policy.Verify("/uploads/videos/abd/seg-001.ts" + query));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/videos/seg.ts" + query));
        Assert.IsType<V.Malformed>(policy.Verify(target.Replace("scope=3", "scope=1", StringComparison.Ordinal)));
        Assert.Equal(StorageErrors.InvalidPathCode,
            policy.GetPublicUrl("videos/other/a.ts", new StoragePublicUrlOptions { ScopePath = "videos/abc" }).Error!.Code);
    }

    // ── Rotation ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(StorageUrlSigningScheme.CloudflareHmac)]
    [InlineData(StorageUrlSigningScheme.Hmac)]
    public void The_new_key_signs_and_the_old_key_still_verifies(StorageUrlSigningScheme scheme)
    {
        var before = Policy(Config(scheme, keys: [("k1", SecretA)]), _clock);
        var oldTarget = Target(before.GetPublicUrl(Object));

        var rotated = Policy(Config(scheme, keys: [("k2", SecretB), ("k1", SecretA)]), _clock);
        var fresh = rotated.GetPublicUrl(Object).ValueOrThrow();

        Assert.Equal("k2", fresh.KeyId);
        Assert.Equal("k2", Assert.IsType<V.Valid>(rotated.Verify(Target(fresh.Url))).KeyId);
        Assert.Equal("k1", Assert.IsType<V.Valid>(rotated.Verify(oldTarget)).KeyId);

        var retired = Policy(Config(scheme, keys: [("k2", SecretB)]), _clock);
        if (scheme == StorageUrlSigningScheme.Hmac)
            Assert.Equal("k1", Assert.IsType<V.UnknownKey>(retired.Verify(oldTarget)).KeyId);
        else
            Assert.IsType<V.BadSignature>(retired.Verify(oldTarget));
    }

    [Fact]
    public void A_key_with_the_same_id_but_another_secret_is_refused()
    {
        var target = Target(Hmac(keys: [("k1", SecretA)]).GetPublicUrl(Object));
        Assert.IsType<V.BadSignature>(Hmac(keys: [("k1", SecretC)]).Verify(target));
    }

    // ── Prefix rules ──────────────────────────────────────────────────────

    [Fact]
    public void Only_the_signed_prefixes_are_signed_and_exempt_ones_stay_public()
    {
        var policy = Cloudflare(config =>
        {
            config.Signing.SignedPrefixes = ["m", "held/"];
            config.Signing.ExemptPrefixes = ["m/public"];
        });

        Assert.True(policy.GetPublicUrl("m/a.webp").ValueOrThrow().IsSigned);
        Assert.True(policy.GetPublicUrl("held/x/y.webp").ValueOrThrow().IsSigned);
        var exempt = policy.GetPublicUrl("m/public/logo.svg").ValueOrThrow();
        Assert.False(exempt.IsSigned);
        Assert.Equal("https://r3.example.test/uploads/m/public/logo.svg", exempt.Url);
        // A prefix is a folder: "m" does not cover "media/...", nor an object named "m".
        Assert.False(policy.GetPublicUrl("media/a.webp").ValueOrThrow().IsSigned);
        Assert.False(policy.GetPublicUrl("m").ValueOrThrow().IsSigned);

        Assert.Equal("m/public/logo.svg", Assert.IsType<V.NotRequired>(policy.Verify("/uploads/m/public/logo.svg")).Path);
        Assert.IsType<V.NotRequired>(policy.Verify("/uploads/theme/x.css?verify=anything"));
        Assert.Equal("m/a.webp", Assert.IsType<V.Missing>(policy.Verify("/uploads/m/a.webp")).Path);
    }

    [Fact]
    public void Look_alike_spellings_of_a_signed_folder_are_still_signed()
    {
        var policy = Cloudflare(config =>
        {
            config.Signing.SignedPrefixes = ["private"];
            config.Signing.ExemptPrefixes = ["private/public"];
        });

        // Names a Windows filesystem treats as the same folder fail closed.
        Assert.IsType<V.Missing>(policy.Verify("/uploads/PRIVATE/a.txt"));
        Assert.IsType<V.Missing>(policy.Verify("/uploads/private./a.txt"));
        Assert.IsType<V.Missing>(policy.Verify("/uploads/private%20/a.txt"));
        Assert.IsType<V.Missing>(policy.Verify("/uploads/private::$INDEX_ALLOCATION/a.txt"));
        // An exempt folder matches exactly: a variant of it is signed.
        Assert.IsType<V.NotRequired>(policy.Verify("/uploads/private/public/a.txt"));
        Assert.IsType<V.Missing>(policy.Verify("/uploads/private/PUBLIC/a.txt"));
    }

    [Fact]
    public void An_unsigned_connection_returns_plain_urls()
    {
        var theme = Policy(new StoragePublicUrlConfig { BaseUrl = "https://r3.example.test" }, _clock, "fraghunt/v2");
        var url = theme.GetPublicUrl("css/site.css").ValueOrThrow();

        Assert.Equal("https://r3.example.test/fraghunt/v2/css/site.css", url.Url);
        Assert.False(url.IsSigned);
        Assert.Null(url.KeyId);
        Assert.Null(url.ExpiresAt);
        Assert.Equal("css/site.css", Assert.IsType<V.NotRequired>(theme.Verify("/fraghunt/v2/css/site.css")).Path);
        Assert.IsType<V.Malformed>(theme.Verify("/uploads/m/a.webp"));
    }

    [Fact]
    public void Requests_outside_the_connection_are_malformed()
    {
        var policy = Cloudflare();
        Assert.IsType<V.Malformed>(policy.Verify("/fraghunt/v2/site.css"));
        Assert.IsType<V.Malformed>(policy.Verify("/UPLOADS/m/a.webp"));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads"));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/"));
        Assert.IsType<V.Malformed>(policy.Verify("/"));
        Assert.IsType<V.Malformed>(policy.Verify(""));
        Assert.IsType<V.Malformed>(policy.Verify("uploads/m/a.webp"));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/m/a.webp#x"));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/" + new string('a', 20_000)));
    }

    // ── Mount prefix modes ────────────────────────────────────────────────

    [Theory]
    [InlineData("https://r3.example.test", StoragePublicUrlPrefixMode.Auto, "https://r3.example.test/uploads/a.txt")]
    [InlineData("https://r3.example.test/uploads", StoragePublicUrlPrefixMode.Auto, "https://r3.example.test/uploads/a.txt")]
    [InlineData("https://r3.example.test/uploads/", StoragePublicUrlPrefixMode.Auto, "https://r3.example.test/uploads/a.txt")]
    [InlineData("https://r3.example.test/uploads", StoragePublicUrlPrefixMode.Always, "https://r3.example.test/uploads/uploads/a.txt")]
    [InlineData("https://r3.example.test/cdn", StoragePublicUrlPrefixMode.Never, "https://r3.example.test/cdn/a.txt")]
    [InlineData("HTTPS://R3.Example.Test:443/Media", StoragePublicUrlPrefixMode.Auto, "https://r3.example.test/Media/uploads/a.txt")]
    [InlineData("https://r3.example.test:8443", StoragePublicUrlPrefixMode.Auto, "https://r3.example.test:8443/uploads/a.txt")]
    public void The_mount_prefix_follows_the_mode(string baseUrl, StoragePublicUrlPrefixMode mode, string expected)
    {
        var policy = Policy(new StoragePublicUrlConfig { BaseUrl = baseUrl, AppendMountPrefix = mode }, _clock);
        Assert.Equal(expected, policy.GetCanonicalUrl("a.txt").ValueOrThrow());
    }

    [Fact]
    public void A_path_based_root_is_not_added_by_auto_but_is_by_always()
    {
        var auto = StoragePublicUrlPolicy.Create(new StoragePublicUrlConfig { BaseUrl = "https://example.test/files" },
            "/srv/www/files", appendByDefault: false, _clock).ValueOrThrow();
        var always = StoragePublicUrlPolicy.Create(new StoragePublicUrlConfig { BaseUrl = "https://example.test", AppendMountPrefix = StoragePublicUrlPrefixMode.Always },
            "/srv/www", appendByDefault: false, _clock).ValueOrThrow();

        Assert.Equal("https://example.test/files/a.txt", auto.GetCanonicalUrl("a.txt").ValueOrThrow());
        Assert.Equal("https://example.test/srv/www/a.txt", always.GetCanonicalUrl("a.txt").ValueOrThrow());
    }

    // ── Encoding ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("m/a b.webp", "/uploads/m/a%20b.webp")]
    [InlineData("m/na\u00efve.webp", "/uploads/m/na%C3%AFve.webp")]
    [InlineData("m/100%.png", "/uploads/m/100%25.png")]
    [InlineData("m/a+b=c&d?e#f.png", "/uploads/m/a%2Bb%3Dc%26d%3Fe%23f.png")]
    [InlineData("m/~keep-._.png", "/uploads/m/~keep-._.png")]
    [InlineData("/m/leading-slash.png", "/uploads/m/leading-slash.png")]
    public void Paths_are_encoded_once_with_the_unreserved_set(string path, string expected)
    {
        var policy = Cloudflare();
        Assert.Equal("https://r3.example.test" + expected, policy.GetCanonicalUrl(path).ValueOrThrow());
        var signed = policy.GetPublicUrl(path).ValueOrThrow();
        Assert.StartsWith("https://r3.example.test" + expected + "?verify=", signed.Url, StringComparison.Ordinal);
        Assert.IsType<V.Valid>(policy.Verify(Target(signed.Url)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("m/")]
    [InlineData("m//a.webp")]
    [InlineData("./m/a.webp")]
    [InlineData("m/../a.webp")]
    [InlineData("m\\a.webp")]
    [InlineData("m/a\u0001.webp")]
    [InlineData("m/a\nb.webp")]
    public void Paths_an_edge_could_normalize_are_refused(string path)
    {
        var policy = Cloudflare();
        Assert.Equal(StorageErrors.InvalidPathCode, policy.GetPublicUrl(path).Error!.Code);
        Assert.Equal(StorageErrors.InvalidPathCode, policy.GetCanonicalUrl(path).Error!.Code);
    }

    [Fact]
    public void A_path_with_an_unpaired_surrogate_is_refused()
    {
        // Built in code: xUnit turns a lone surrogate in InlineData into U+FFFD.
        var path = "m/" + '\ud800' + ".webp";
        Assert.Equal(StorageErrors.InvalidPathCode, Cloudflare().GetPublicUrl(path).Error!.Code);
        Assert.Equal(StorageErrors.InvalidPathCode, Cloudflare().GetCanonicalUrl(path).Error!.Code);
    }

    [Fact]
    public void Equivalent_request_encodings_verify_and_broken_ones_do_not()
    {
        var policy = Cloudflare();
        var target = Target(policy.GetPublicUrl("m/caf\u00e9 x.webp"));
        var query = target[target.IndexOf('?')..];

        Assert.IsType<V.Valid>(policy.Verify("/uploads/m/caf%c3%a9%20x.webp" + query));
        Assert.IsType<V.Valid>(policy.Verify("/upl%6Fads/m/caf%C3%A9 x.webp" + query));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/m/caf%zz.webp" + query));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/m/caf%C3.webp" + query));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/m%2Fcaf.webp" + query));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/m/%2E%2E/x.webp" + query));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/m//caf.webp" + query));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/m\\caf.webp" + query));
        Assert.IsType<V.Malformed>(policy.Verify("/uploads/m/%00.webp" + query));
    }

    // ── Signed extras ─────────────────────────────────────────────────────

    [Fact]
    public void Extras_need_the_hmac_scheme_and_a_signed_path()
    {
        var cloudflare = Cloudflare();
        Assert.Equal(StorageErrors.UnsupportedCode,
            cloudflare.GetPublicUrl(Object, new StoragePublicUrlOptions { DownloadName = "a.webp" }).Error!.Code);

        var hmac = Hmac(config => config.Signing.ExemptPrefixes = ["public"]);
        Assert.Equal(StorageErrors.UnsupportedCode,
            hmac.GetPublicUrl("public/a.webp", new StoragePublicUrlOptions { DownloadName = "a.webp" }).Error!.Code);
        Assert.Equal(StorageErrors.InvalidPathCode,
            hmac.GetPublicUrl(Object, new StoragePublicUrlOptions { DownloadName = "a/b.webp" }).Error!.Code);
        Assert.Equal(StorageErrors.InvalidPathCode,
            hmac.GetPublicUrl(Object, new StoragePublicUrlOptions { DownloadName = new string('a', 256) }).Error!.Code);
        Assert.Equal(StorageErrors.InvalidPathCode,
            hmac.GetPublicUrl(Object, new StoragePublicUrlOptions { Disposition = (StorageContentDisposition)7 }).Error!.Code);
        Assert.Equal(StorageErrors.InvalidPathCode,
            hmac.GetPublicUrl(Object, new StoragePublicUrlOptions { ScopePath = "a//b" }).Error!.Code);
    }

    [Fact]
    public void The_verifier_hands_back_the_content_disposition()
    {
        var policy = Hmac();
        var download = policy.GetPublicUrl("demos/match.dem", new StoragePublicUrlOptions { DownloadName = "R\u00e9sum\u00e9 \"final\".dem" });
        var inline = policy.GetPublicUrl("m/doc.pdf", new StoragePublicUrlOptions { Disposition = StorageContentDisposition.Inline });
        var named = policy.GetPublicUrl("m/doc.pdf", new StoragePublicUrlOptions { DownloadName = "doc.pdf", Disposition = StorageContentDisposition.Inline });

        Assert.Equal("attachment; filename=\"R_sum_ _final_.dem\"; filename*=UTF-8''R%C3%A9sum%C3%A9%20%22final%22.dem",
            Assert.IsType<V.Valid>(policy.Verify(Target(download))).GetContentDisposition());
        Assert.Equal("inline", Assert.IsType<V.Valid>(policy.Verify(Target(inline))).GetContentDisposition());
        Assert.Equal("inline; filename=\"doc.pdf\"; filename*=UTF-8''doc.pdf",
            Assert.IsType<V.Valid>(policy.Verify(Target(named))).GetContentDisposition());
        Assert.Null(Assert.IsType<V.Valid>(policy.Verify(Target(policy.GetPublicUrl("m/doc.pdf")))).GetContentDisposition());
    }

    [Fact]
    public void A_custom_parameter_name_sets_the_separator()
    {
        var policy = Cloudflare(config => config.Signing.ParameterName = "tok");
        var url = policy.GetPublicUrl(Object).ValueOrThrow().Url;
        Assert.Contains("?tok=", url, StringComparison.Ordinal);
        Assert.IsType<V.Valid>(policy.Verify(Target(url)));
        Assert.Equal(5, StorageCloudflareRules.Build(policy).ValueOrThrow().SeparatorLength);
    }

    [Fact]
    public void A_clock_outside_ten_digit_timestamps_fails_signing()
    {
        _clock.Now = DateTimeOffset.FromUnixTimeSeconds(999_999_999 - 40_000);
        Assert.Equal(StorageErrors.UnavailableCode, Cloudflare().GetPublicUrl(Object).Error!.Code);
        Assert.Equal("https://r3.example.test/uploads/" + Object, Cloudflare().GetCanonicalUrl(Object).ValueOrThrow());
    }

    [Fact]
    public void The_info_describes_the_policy()
    {
        var info = Cloudflare(config => config.Signing.SignedPrefixes = ["m"], keys: [("k2", SecretB), ("k1", SecretA)]).GetPublicUrlInfo().ValueOrThrow();

        Assert.Equal("https://r3.example.test/uploads", info.RootUrl);
        Assert.Equal("r3.example.test", info.Host);
        Assert.Equal("/uploads", info.UrlPathPrefix);
        Assert.Equal(["k2", "k1"], info.KeyIds);
        Assert.Equal(TimeSpan.FromHours(6), info.Window);
        Assert.Equal(TimeSpan.FromHours(12), info.Lifetime);
        Assert.Equal(TimeSpan.FromMinutes(1), info.ClockSkew);
        Assert.Equal(["m"], info.SignedPrefixes);
    }

    [Fact]
    public void A_policy_is_a_snapshot_of_the_settings()
    {
        var config = Config();
        var policy = Policy(config, _clock);
        var before = policy.GetPublicUrl(Object).ValueOrThrow().Url;
        config.Signing.Keys[0].Secret = SecretB;
        config.BaseUrl = "https://other.example.test";
        Assert.Equal(before, policy.GetPublicUrl(Object).ValueOrThrow().Url);
    }
}
