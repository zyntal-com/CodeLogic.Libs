using BenchmarkDotNet.Attributes;
using CL.Data.Caching;
using CL.Common.Hashing;

namespace Data.Benchmarks;

/// <summary>Isolate digest time from encoding query parameters and cache lookup.</summary>
public class CacheHashBenchmarks
{
    [Params(8, 32, 256, 4096)] public int Bytes { get; set; }
    public IEnumerable<CacheHashAlgorithm> Supported => Enum.GetValues<CacheHashAlgorithm>().Where(CacheHashAlgorithms.IsSupported);
    [ParamsSource(nameof(Supported))] public CacheHashAlgorithm Algorithm { get; set; }
    private byte[] _input = [];

    [GlobalSetup]
    public void Setup()
    {
        _input = new byte[Bytes];
        new Random(42).NextBytes(_input);
    }

    [Benchmark]
    public UInt128 Digest()
    {
        if (Algorithm == CacheHashAlgorithm.XxHash3_64) return FastHash.XxHash3(_input);
        return ResultCacheKey.Create(Algorithm, _input).Digest;
    }
}
