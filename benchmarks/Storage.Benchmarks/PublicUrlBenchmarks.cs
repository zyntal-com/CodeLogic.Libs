using BenchmarkDotNet.Attributes;
using CL.Storage.Configuration;
using CL.Storage.Models;
using CL.Storage.PublicUrls;

namespace Storage.Benchmarks;

/// <summary>
/// Signing and verifying 1,000 public URLs (one page of a media gallery):
/// <c>dotnet run -c Release --project benchmarks/Storage.Benchmarks -- --filter *PublicUrl*</c>.
/// </summary>
[MemoryDiagnoser]
public class PublicUrlBenchmarks
{
    private const string FakeSecret = "fake-benchmark-secret-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private StoragePublicUrlPolicy _cloudflare = null!;
    private StoragePublicUrlPolicy _hmac = null!;
    private string[] _paths = null!;
    private string[] _signedTargets = null!;

    [GlobalSetup]
    public void Setup()
    {
        _cloudflare = Create(StorageUrlSigningScheme.CloudflareHmac);
        _hmac = Create(StorageUrlSigningScheme.Hmac);
        _paths = [.. Enumerable.Range(0, 1000).Select(index => $"m/{Guid.CreateVersion7():N}-{index}.webp")];
        _signedTargets = [.. _cloudflare.GetPublicUrls(_paths).Select(url => new Uri(url.Value!.Url).PathAndQuery)];
    }

    private static StoragePublicUrlPolicy Create(StorageUrlSigningScheme scheme) =>
        StoragePublicUrlPolicy.Create(new StoragePublicUrlConfig
        {
            BaseUrl = "https://r3.example.test",
            Signing = new StorageUrlSigningConfig
            {
                Scheme = scheme,
                WindowSeconds = 21_600,
                LifetimeSeconds = 43_200,
                Keys = [new StorageUrlSigningKeyConfig { KeyId = "k1", Secret = FakeSecret }]
            }
        }, "uploads").Value!;

    [Benchmark(Baseline = true, Description = "CloudflareHmac: sign 1,000 one by one")]
    public int SignCloudflare()
    {
        var length = 0;
        foreach (var path in _paths)
            length += _cloudflare.GetPublicUrl(path).Value!.Url.Length;
        return length;
    }

    [Benchmark(Description = "CloudflareHmac: sign 1,000 as a batch")]
    public int SignCloudflareBatch() => _cloudflare.GetPublicUrls(_paths).Count;

    [Benchmark(Description = "Hmac v1: sign 1,000 one by one")]
    public int SignHmac()
    {
        var length = 0;
        foreach (var path in _paths)
            length += _hmac.GetPublicUrl(path).Value!.Url.Length;
        return length;
    }

    [Benchmark(Description = "CloudflareHmac: verify 1,000")]
    public int VerifyCloudflare()
    {
        var valid = 0;
        foreach (var target in _signedTargets)
        {
            if (_cloudflare.Verify(target) is StoragePublicUrlVerification.Valid)
                valid++;
        }
        return valid;
    }
}
