using CL.Storage.Configuration;
using CL.Storage.Models;
using CL.Storage.PublicUrls;
using CodeLogic.Core.Results;

namespace Storage.Tests.PublicUrls;

/// <summary>A clock the tests move by hand.</summary>
internal sealed class PublicUrlClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

internal static class PublicUrlTestSupport
{
    // Fake secrets: never real ones.
    public const string SecretA = "fake-test-secret-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    public const string SecretB = "fake-test-secret-BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    public const string SecretC = "fake-test-secret-CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";

    /// <summary>2027-01-01T03:25:45Z: inside a 6-hour window that starts at midnight.</summary>
    public static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_798_761_600 + 12_345);

    public static StoragePublicUrlConfig Config(
        StorageUrlSigningScheme scheme = StorageUrlSigningScheme.CloudflareHmac,
        string baseUrl = "https://r3.example.test",
        int window = 21_600,
        int lifetime = 43_200,
        params (string Id, string Secret)[] keys)
    {
        return new StoragePublicUrlConfig
        {
            BaseUrl = baseUrl,
            Signing = new StorageUrlSigningConfig
            {
                Scheme = scheme,
                WindowSeconds = window,
                LifetimeSeconds = lifetime,
                Keys = [.. (keys.Length == 0 ? [("k1", SecretA)] : keys).Select(key => new StorageUrlSigningKeyConfig { KeyId = key.Id, Secret = key.Secret })]
            }
        };
    }

    public static StoragePublicUrlPolicy Policy(StoragePublicUrlConfig config, TimeProvider clock, string mountPrefix = "uploads") =>
        StoragePublicUrlPolicy.Create(config, mountPrefix, clock).ValueOrThrow();

    /// <summary>The path and query of an absolute URL, exactly as written (what a browser sends).</summary>
    public static string Target(string url)
    {
        var authority = url.IndexOf("://", StringComparison.Ordinal) + 3;
        return url[url.IndexOf('/', authority)..];
    }

    public static string Target(Result<StoragePublicUrl> url) => Target(url.ValueOrThrow().Url);

    /// <summary>The value of a success; a failure fails the test with its error.</summary>
    public static T ValueOrThrow<T>(this Result<T> result) =>
        result.IsFailure ? throw new Xunit.Sdk.XunitException($"Expected success, got {result.Error}") : result.Value!;
}
