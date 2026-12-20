using CL.Storage.Configuration;
using CL.Storage.Models;
using CL.Storage.PublicUrls;
using Xunit;
using static Storage.Tests.PublicUrls.PublicUrlTestSupport;

namespace Storage.Tests.PublicUrls;

/// <summary>
/// The S3Query scheme: Signature Version 4 query-signed GET URLs that the S3 server checks itself. The known answers are
/// AWS's documented example and a URL from an independent Python signer whose output SeaweedFS 4.58 accepts (and refused when altered).
/// </summary>
public sealed class S3QuerySigningTests
{
    private const string KeyId = "TESTKEYID000000000";

    private static StoragePublicUrlConfig S3Config(string baseUrl = "https://cdn.example.test/users", int window = 3_600, int lifetime = 7_200,
        string region = "us-east-1", params (string Id, string Secret)[] keys)
    {
        var config = Config(StorageUrlSigningScheme.S3Query, baseUrl, window, lifetime, keys.Length == 0 ? [(KeyId, SecretA)] : keys);
        config.Signing.ParameterName = "session";
        config.Signing.Region = region;
        return config;
    }

    [Fact]
    public void Matches_the_AWS_documentation_example()
    {
        // "Authenticating Requests: Using Query Parameters (AWS Signature Version 4)": GET /test.txt, 2013-05-24, 86400 s.
        var config = S3Config("https://examplebucket.s3.amazonaws.com", window: 3_600, lifetime: 86_400,
            keys: [("AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY")]);
        config.AppendMountPrefix = StoragePublicUrlPrefixMode.Never;
        var clock = new PublicUrlClock(new DateTimeOffset(2013, 5, 24, 0, 10, 0, TimeSpan.Zero));
        var url = Policy(config, clock, mountPrefix: "").GetPublicUrl("test.txt").ValueOrThrow();
        Assert.Equal(
            "https://examplebucket.s3.amazonaws.com/test.txt?X-Amz-Algorithm=AWS4-HMAC-SHA256" +
            "&X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20130524%2Fus-east-1%2Fs3%2Faws4_request&X-Amz-Date=20130524T000000Z" +
            "&X-Amz-Expires=86400&X-Amz-SignedHeaders=host" +
            "&X-Amz-Signature=aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404", url.Url);
        Assert.True(url.IsSigned);
        Assert.Equal("AKIAIOSFODNN7EXAMPLE", url.KeyId);
        Assert.Equal(new DateTimeOffset(2013, 5, 25, 0, 0, 0, TimeSpan.Zero), url.ExpiresAt);
    }

    [Fact]
    public void Matches_an_independent_signer_with_a_binding()
    {
        var clock = new PublicUrlClock(DateTimeOffset.FromUnixTimeSeconds(1_798_761_600 + 1_234));
        var url = Policy(S3Config(), clock).GetPublicUrl("m/0b9f3c1e-4d1a.webp", new StoragePublicUrlOptions { Binding = "a1b2c3d4e5f6" }).ValueOrThrow();
        Assert.Equal(
            "https://cdn.example.test/users/uploads/m/0b9f3c1e-4d1a.webp?X-Amz-Algorithm=AWS4-HMAC-SHA256" +
            "&X-Amz-Credential=TESTKEYID000000000%2F20270101%2Fus-east-1%2Fs3%2Faws4_request&X-Amz-Date=20270101T000000Z" +
            "&X-Amz-Expires=7200&X-Amz-SignedHeaders=host&session=a1b2c3d4e5f6" +
            "&X-Amz-Signature=0d11622d104ed69a12b491e1299ed9c6b1fd1615b76d1f6250530c2c8ad42917", url.Url);
    }

    [Fact]
    public void A_url_is_the_same_all_window_and_differs_per_binding()
    {
        var clock = new PublicUrlClock(Now);
        var policy = Policy(S3Config(), clock);
        var a = policy.GetPublicUrl("m/a.webp", new StoragePublicUrlOptions { Binding = "session-a" }).ValueOrThrow().Url;
        clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(a, policy.GetPublicUrl("m/a.webp", new StoragePublicUrlOptions { Binding = "session-a" }).ValueOrThrow().Url);
        Assert.NotEqual(a, policy.GetPublicUrl("m/a.webp", new StoragePublicUrlOptions { Binding = "session-b" }).ValueOrThrow().Url);
        Assert.NotEqual(a, policy.GetPublicUrl("m/a.webp").ValueOrThrow().Url);
    }

    [Fact]
    public void Verifies_its_own_urls_and_refuses_changes()
    {
        var clock = new PublicUrlClock(Now);
        var policy = Policy(S3Config(), clock);
        var target = Target(policy.GetPublicUrl("m/a.webp", new StoragePublicUrlOptions { Binding = "session-a" }));

        var valid = Assert.IsType<StoragePublicUrlVerification.Valid>(policy.Verify(target, clock.Now));
        Assert.Equal(KeyId, valid.KeyId);
        Assert.Equal("m/a.webp", valid.Path);
        Assert.IsType<StoragePublicUrlVerification.BadSignature>(policy.Verify(target.Replace("session-a", "session-b"), clock.Now));
        Assert.IsType<StoragePublicUrlVerification.BadSignature>(policy.Verify(target.Replace("&session=session-a", ""), clock.Now));
        Assert.IsType<StoragePublicUrlVerification.BadSignature>(policy.Verify(target.Replace("m/a.webp", "m/b.webp"), clock.Now));
        Assert.IsType<StoragePublicUrlVerification.BadSignature>(policy.Verify(target.Replace("X-Amz-Expires=7200", "X-Amz-Expires=7000"), clock.Now));
        Assert.IsType<StoragePublicUrlVerification.Missing>(policy.Verify("/users/uploads/m/a.webp?session=session-a", clock.Now));
        Assert.IsType<StoragePublicUrlVerification.Expired>(policy.Verify(target, clock.Now.AddHours(3)));
        Assert.IsType<StoragePublicUrlVerification.Malformed>(policy.Verify(target.Replace("X-Amz-Expires=7200", "X-Amz-Expires=90000"), clock.Now));
    }

    [Fact]
    public void Another_key_or_region_is_refused()
    {
        var clock = new PublicUrlClock(Now);
        var target = Target(Policy(S3Config(), clock).GetPublicUrl("m/a.webp"));
        Assert.IsType<StoragePublicUrlVerification.UnknownKey>(Policy(S3Config(keys: [("OTHERKEY", SecretB)]), clock).Verify(target, clock.Now));
        Assert.IsType<StoragePublicUrlVerification.Malformed>(Policy(S3Config(region: "eu-west-1"), clock).Verify(target, clock.Now));
        Assert.IsType<StoragePublicUrlVerification.BadSignature>(Policy(S3Config(keys: [(KeyId, SecretB)]), clock).Verify(target, clock.Now));
    }

    [Fact]
    public void Bindings_need_S3Query_and_plain_characters()
    {
        var clock = new PublicUrlClock(Now);
        var cloudflare = Policy(Config(), clock);
        Assert.True(cloudflare.GetPublicUrl("m/a.webp", new StoragePublicUrlOptions { Binding = "x" }).IsFailure);
        var s3 = Policy(S3Config(), clock);
        Assert.True(s3.GetPublicUrl("m/a.webp", new StoragePublicUrlOptions { Binding = "has space" }).IsFailure);
        Assert.True(s3.GetPublicUrl("m/a.webp", new StoragePublicUrlOptions { Binding = new string('a', 129) }).IsFailure);
        Assert.True(s3.GetPublicUrl("m/a.webp", new StoragePublicUrlOptions { DownloadName = "a.webp" }).IsFailure);
    }

    [Fact]
    public void Config_checks_the_region_and_the_parameter_name()
    {
        var config = S3Config();
        config.Signing.Region = "EU West";
        Assert.True(StoragePublicUrlPolicy.Create(config, "uploads").IsFailure);
        config = S3Config();
        config.Signing.ParameterName = "X-Amz-Session";
        Assert.True(StoragePublicUrlPolicy.Create(config, "uploads").IsFailure);
        Assert.True(StoragePublicUrlPolicy.Create(S3Config(), "uploads").IsSuccess);
    }
}
