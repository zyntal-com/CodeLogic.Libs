using System.Net;
using System.Text.Json;
using CL.Storage.Configuration;
using CL.Storage.Models;
using Xunit;
using static Storage.Tests.PublicUrls.PublicUrlTestSupport;

namespace Storage.Tests.PublicUrls;

/// <summary>
/// Known-answer vectors computed by an independent implementation (Python's hmac, hashlib, base64 and
/// urllib.parse.quote) in <c>make_vectors.py</c>:
/// <code>python -X utf8 tests/Storage.Tests/PublicUrls/make_vectors.py &gt; tests/Storage.Tests/PublicUrls/vectors.json</code>
/// The Worker sample checks the same file (<c>node samples/Storage.PublicUrls.Worker/check-vectors.mjs</c>).
/// </summary>
/// <remarks>
/// Cloudflare's token-authentication page gives example MACs (for <c>mysecrettoken</c> and <c>/images/cat.jpg</c>),
/// but they do not reproduce with HMAC-SHA256 under any message layout (checked with path, URL, separator and
/// timestamp variants), so they are illustrative and not used. Cloudflare's Worker example "Sign requests", which its
/// docs call compatible with <c>is_timed_hmac_valid_v0</c>, signs <c>pathname + timestamp</c> with HMAC-SHA256: the
/// layout these vectors use.
/// </remarks>
public sealed class PublicUrlVectorTests
{
    public static TheoryData<string> Names() => [.. Load().Select(vector => vector.GetProperty("name").GetString()!)];

    private static List<JsonElement> Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "PublicUrls", "vectors.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return [.. document.RootElement.GetProperty("vectors").EnumerateArray().Select(vector => vector.Clone())];
    }

    private static JsonElement Vector(string name) => Load().Single(vector => vector.GetProperty("name").GetString() == name);

    private static (StoragePublicUrlConfig Config, string MountPrefix, PublicUrlClock Clock, StoragePublicUrlOptions? Options) Setup(JsonElement vector)
    {
        var config = new StoragePublicUrlConfig
        {
            BaseUrl = vector.GetProperty("baseUrl").GetString(),
            AppendMountPrefix = Enum.Parse<StoragePublicUrlPrefixMode>(vector.GetProperty("appendMountPrefix").GetString()!),
            Signing = new StorageUrlSigningConfig
            {
                Scheme = Enum.Parse<StorageUrlSigningScheme>(vector.GetProperty("scheme").GetString()!),
                WindowSeconds = vector.GetProperty("windowSeconds").GetInt32(),
                LifetimeSeconds = vector.GetProperty("lifetimeSeconds").GetInt32(),
                ParameterName = vector.GetProperty("parameterName").GetString()!,
                Keys = [new StorageUrlSigningKeyConfig { KeyId = vector.GetProperty("keyId").GetString()!, Secret = vector.GetProperty("secret").GetString()! }]
            }
        };
        var clock = new PublicUrlClock(DateTimeOffset.FromUnixTimeSeconds(vector.GetProperty("now").GetInt64()));
        StoragePublicUrlOptions? options = null;
        if (vector.TryGetProperty("options", out var raw))
        {
            options = new StoragePublicUrlOptions
            {
                DownloadName = raw.TryGetProperty("downloadName", out var name) ? name.GetString() : null,
                Disposition = raw.TryGetProperty("disposition", out var disposition) ? Enum.Parse<StorageContentDisposition>(disposition.GetString()!) : null,
                ScopePath = raw.TryGetProperty("scopePath", out var scope) ? scope.GetString() : null,
                ClientAddress = raw.TryGetProperty("clientAddress", out var address) ? IPAddress.Parse(address.GetString()!) : null
            };
        }
        return (config, vector.GetProperty("mountPrefix").GetString()!, clock, options);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Signing_matches_the_independent_implementation(string name)
    {
        var vector = Vector(name);
        var (config, mountPrefix, clock, options) = Setup(vector);
        var policy = Policy(config, clock, mountPrefix);

        var url = policy.GetPublicUrl(vector.GetProperty("path").GetString()!, options).ValueOrThrow();

        Assert.Equal(vector.GetProperty("expectedUrl").GetString(), url.Url);
        Assert.True(url.IsSigned);
        Assert.Equal(vector.GetProperty("keyId").GetString(), url.KeyId);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(vector.GetProperty("expectedExpiresAt").GetInt64()), url.ExpiresAt);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void The_independent_url_verifies(string name)
    {
        var vector = Vector(name);
        var (config, mountPrefix, clock, options) = Setup(vector);
        var policy = Policy(config, clock, mountPrefix);

        var result = policy.Verify(Target(vector.GetProperty("expectedUrl").GetString()!), clientAddress: options?.ClientAddress);

        var valid = Assert.IsType<StoragePublicUrlVerification.Valid>(result);
        Assert.Equal(vector.GetProperty("keyId").GetString(), valid.KeyId);
        Assert.Equal(vector.GetProperty("path").GetString(), valid.Path);
        Assert.Equal(options?.DownloadName, valid.DownloadName);
        Assert.Equal(options?.Disposition, valid.Disposition);
        Assert.Equal(options?.ScopePath, valid.ScopePath);
    }
}
