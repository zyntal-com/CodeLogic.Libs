using CL.Data.Caching;
using CodeLogic.Core.Results;
using Xunit;

namespace Data.Tests.Caching;

/// <summary>
/// <c>RefreshAsync</c> reads the warm results before it publishes them. A write that finishes in between must not be
/// hidden by the rows that were read before it.
/// </summary>
public sealed class DataCacheRefreshRaceTests
{
    private const string Table = "main|table:t";
    private const string Other = "main|table:other";

    private sealed class Source
    {
        public long Version;
        public int Loads;
        public TaskCompletionSource? Reading;   // completed when a load has read the version
        public TaskCompletionSource? Release;   // the load returns when this completes

        public async ValueTask<Result<(object Value, long Size, IReadOnlyList<string> Tags)>> Load(CancellationToken _)
        {
            Interlocked.Increment(ref Loads);
            var read = Interlocked.Read(ref Version);
            if (Release is { } release)
            {
                Reading!.TrySetResult();
                await release.Task;
            }
            return ((object)read, 1L, (IReadOnlyList<string>)[Table]);
        }

        public void Block()
        {
            Reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private static async Task<long> Read(DataCache cache, CachePolicy policy, Source source) =>
        (long)(await cache.GetOrLoadAsync(42, policy, source.Load, CancellationToken.None)).ValueOrThrow();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refresh_that_read_before_a_write_does_not_hide_the_write(bool shielded)
    {
        var cache = new DataCache();
        var policy = new CachePolicy { Ttl = TimeSpan.FromMinutes(5), Refresh = TimeSpan.FromMinutes(1), InvalidateOnWrite = !shielded };
        var source = new Source();
        Assert.Equal(0L, await Read(cache, policy, source));

        // The refresh reads version 0, then a write to the table completes before the refresh publishes.
        source.Block();
        var refresh = cache.RefreshAsync([Table]).AsTask();
        await source.Reading!.Task;
        source.Version = 1;
        cache.Invalidate([Table]);
        var release = source.Release!;
        source.Release = null;
        release.SetResult();
        var reloaded = await refresh;

        if (shielded)
        {
            // Stale-while-refresh: it may serve what was read, but stays due, and the next tick reads the write.
            Assert.Equal(1, await cache.RefreshDueAsync());
            Assert.Equal(1L, await Read(cache, policy, source));
        }
        else
        {
            Assert.Equal(0, reloaded);
            Assert.Equal(1L, await Read(cache, policy, source));   // dropped: read again
        }
    }

    [Fact]
    public async Task A_write_to_another_table_does_not_cost_the_refreshed_result()
    {
        var cache = new DataCache();
        var policy = new CachePolicy { Ttl = TimeSpan.FromMinutes(5), Refresh = TimeSpan.FromMinutes(1) };
        var source = new Source();
        Assert.Equal(0L, await Read(cache, policy, source));

        source.Block();
        var refresh = cache.RefreshAsync([Table]).AsTask();
        await source.Reading!.Task;
        cache.Invalidate([Other]);
        var release = source.Release!;
        source.Release = null;
        release.SetResult();

        Assert.Equal(1, await refresh);
        var loads = source.Loads;
        Assert.Equal(0L, await Read(cache, policy, source));   // a hit: stored by the refresh
        Assert.Equal(loads, source.Loads);
    }
}
