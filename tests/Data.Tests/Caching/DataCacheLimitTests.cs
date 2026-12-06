using CL.Data.Caching;
using CL.Data.Configuration;
using CodeLogic.Core.Results;
using Xunit;

namespace Data.Tests.Caching;

public sealed class DataCacheLimitTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 16)]
    [InlineData(100, 0)]
    public async Task A_limit_of_zero_means_no_limit(int maxEntries, int maxMemoryMb)
    {
        using var cache = new DataCache(new DataCacheConfig { MaxEntries = maxEntries, MaxMemoryMb = maxMemoryMb });
        var policy = CachePolicy.For(TimeSpan.FromMinutes(5));

        for (var i = 0; i < 500; i++)
        {
            var value = (object)i;
            (await cache.GetOrLoadAsync((UInt128)i, policy,
                _ => ValueTask.FromResult<Result<(object Value, long Size, IReadOnlyList<string> Tags)>>((value, 1L, (IReadOnlyList<string>)["main|table:t"])),
                CancellationToken.None)).ValueOrThrow();
        }

        // Only an entry limit evicts: with none, everything stored is still there.
        if (maxEntries == 0) Assert.Equal(500, cache.Statistics.Count);
        else Assert.InRange(cache.Statistics.Count, 1, maxEntries);
    }
}
