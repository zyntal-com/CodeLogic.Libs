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

    internal static void Profile()
    {
        Console.WriteLine($"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}, {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, AES-NI={System.Runtime.Intrinsics.X86.Aes.IsSupported}");
        Console.WriteLine("Algorithm,Bytes,Operation,ns/op,B/op");
        var bench = new CacheHashBenchmarks();
        foreach (var size in new[] { 8, 32, 256, 4096 })
        foreach (var algorithm in bench.Supported)
        {
            bench.Bytes = size;
            bench.Algorithm = algorithm;
            bench.Setup();
            foreach (Func<UInt128> operation in new Func<UInt128>[] { bench.Digest, bench.EncodeAndHash })
            {
                const int calls = 50_000;
                var times = new double[7];
                long bytes = 0;
                UInt128 sum = 0;
                for (int batch = -2; batch < times.Length; batch++)
                {
                    long allocated = GC.GetAllocatedBytesForCurrentThread();
                    long start = System.Diagnostics.Stopwatch.GetTimestamp();
                    for (int i = 0; i < calls; i++) sum += operation();
                    var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);
                    if (batch < 0) continue;
                    bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
                    times[batch] = elapsed.TotalNanoseconds / calls;
                }
                GC.KeepAlive(sum);
                Array.Sort(times);
                Console.WriteLine(FormattableString.Invariant($"{algorithm},{size},{operation.Method.Name},{times[3]:F1},{(double)bytes / (calls * times.Length):F1}"));
            }
        }
    }

    [GlobalSetup]
    public void Setup()
    {
        _input = new byte[Bytes];
        new Random(42).NextBytes(_input);
    }

    [Benchmark]
    public UInt128 EncodeAndHash()
    {
        var writer = new CacheKeyWriter(stackalloc byte[512]);
        byte[]? rented = null;
        try
        {
            writer.WriteUInt128(1);
            writer.BeginParameter();
            writer.WriteObject(_input, 0);
            return writer.Finish(Algorithm, out rented).Digest;
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            writer.Dispose();
        }
    }

    [Benchmark]
    public UInt128 Digest()
    {
        if (Algorithm == CacheHashAlgorithm.XxHash3_64) return FastHash.XxHash3(_input);
        return ResultCacheKey.Create(Algorithm, _input).Digest;
    }
}
