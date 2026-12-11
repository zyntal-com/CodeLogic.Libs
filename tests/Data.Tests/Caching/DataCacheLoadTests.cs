using CL.Data.Caching;
using CodeLogic.Core.Results;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Data.Tests.Caching;

/// <summary>Loads, writes and hits on the lock-free store: what a write to one table means for loads of another, and for loads of the same key.</summary>
public sealed class DataCacheLoadTests
{
    private const string Orders = "main|table:orders";
    private const string Customers = "main|table:customers";
    private static readonly CachePolicy Policy = CachePolicy.For(TimeSpan.FromMinutes(5));

    /// <summary>A loader that reads <c>Version</c>, then waits to be released.</summary>
    private sealed class Gate(string tag)
    {
        public long Version;
        public int Loads;
        public readonly TaskCompletionSource Reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<Result<(object Value, long Size, IReadOnlyList<string> Tags)>> Load(CancellationToken _)
        {
            Interlocked.Increment(ref Loads);
            var read = Interlocked.Read(ref Version);
            Reading.TrySetResult();
            await Release.Task;
            return ((object)read, 1L, (IReadOnlyList<string>)[tag]);
        }
    }

    private static ValueTask<Result<(object Value, long Size, IReadOnlyList<string> Tags)>> Fail(CancellationToken _) =>
        throw new InvalidOperationException("The result should have come from the cache.");

    [Fact]
    public async Task Colliding_verified_keys_load_concurrently_and_refresh_independently()
    {
        using var cache = new DataCache();
        var key = new ResultCacheKey(7, Algorithm: CacheHashAlgorithm.XxHash3_64, Verification: new byte[] { 1 });
        var other = key with { Verification = new byte[] { 2 } };
        var policy = Policy with { InvalidateOnWrite = false };
        var a = new Gate(Orders) { Version = 1 };
        var b = new Gate(Customers) { Version = 2 };
        var first = cache.GetOrLoadAsync(key, policy, a.Load, default).AsTask();
        var second = cache.GetOrLoadAsync(other, policy, b.Load, default).AsTask();
        try { await Task.WhenAll(a.Reading.Task, b.Reading.Task).WaitAsync(TimeSpan.FromSeconds(5)); }
        finally { a.Release.TrySetResult(); b.Release.TrySetResult(); }
        Assert.Equal(1L, (long)(await first).ValueOrThrow());
        Assert.Equal(2L, (long)(await second).ValueOrThrow());
        a.Version = 3;
        Assert.Equal(1, await cache.RefreshAsync([Orders]));
        Assert.Equal(3L, (long)(await cache.GetOrLoadAsync(key, policy, Fail, default)).ValueOrThrow());
        Assert.Equal(2L, (long)(await cache.GetOrLoadAsync(other, policy, Fail, default)).ValueOrThrow());
    }

    [Fact]
    public async Task A_write_to_another_table_does_not_keep_a_result_out_of_the_cache()
    {
        using var cache = new DataCache();
        var gate = new Gate(Orders);
        var reading = cache.GetOrLoadAsync(1, Policy, gate.Load, CancellationToken.None).AsTask();
        await gate.Reading.Task;

        cache.Invalidate([Customers]);   // while the orders query is being read
        gate.Release.SetResult();
        Assert.Equal(0L, (long)(await reading).ValueOrThrow());

        Assert.Equal(0L, (long)(await cache.GetOrLoadAsync(1, Policy, Fail, CancellationToken.None)).ValueOrThrow());
        Assert.Equal((1L, 1L), (cache.Hits, cache.Misses));
    }

    [Fact]
    public async Task A_write_to_its_own_table_does()
    {
        using var cache = new DataCache();
        var gate = new Gate(Orders);
        var reading = cache.GetOrLoadAsync(1, Policy, gate.Load, CancellationToken.None).AsTask();
        await gate.Reading.Task;

        gate.Version = 1;
        cache.Invalidate([Orders]);
        gate.Release.SetResult();
        Assert.Equal(0L, (long)(await reading).ValueOrThrow());   // the caller that was already waiting gets what was read

        Assert.Equal(0, cache.Statistics.Count);
        var after = new Gate(Orders) { Version = 1 };
        after.Release.SetResult();
        Assert.Equal(1L, (long)(await cache.GetOrLoadAsync(1, Policy, after.Load, CancellationToken.None)).ValueOrThrow());
    }

    [Fact]
    public async Task An_overtaken_load_neither_stores_its_result_nor_disturbs_the_load_that_replaced_it()
    {
        using var cache = new DataCache();

        // A reads version 0 and is held.
        var a = new Gate(Orders);
        var readingA = cache.GetOrLoadAsync(1, Policy, a.Load, CancellationToken.None).AsTask();
        await a.Reading.Task;

        // A write commits. B arrives after it: it must not join A, and reads version 1.
        cache.Invalidate([Orders]);
        var b = new Gate(Orders) { Version = 1 };
        var readingB = cache.GetOrLoadAsync(1, Policy, b.Load, CancellationToken.None).AsTask();
        await b.Reading.Task;

        // C arrives while B is reading: it joins B (one load, not two).
        var c = new Gate(Orders) { Version = 1 };
        var readingC = cache.GetOrLoadAsync(1, Policy, c.Load, CancellationToken.None).AsTask();

        // A finishes last but one: nothing of it stays, and B is still the load of the key.
        a.Release.SetResult();
        Assert.Equal(0L, (long)(await readingA).ValueOrThrow());
        Assert.Equal(0, cache.Statistics.Count);
        var d = new Gate(Orders) { Version = 1 };
        var readingD = cache.GetOrLoadAsync(1, Policy, d.Load, CancellationToken.None).AsTask();

        b.Release.SetResult();
        Assert.Equal(1L, (long)(await readingB).ValueOrThrow());
        Assert.Equal(1L, (long)(await readingC).ValueOrThrow());
        Assert.Equal(1L, (long)(await readingD).ValueOrThrow());
        Assert.Equal((0, 0), (c.Loads, d.Loads));
        Assert.Equal(1L, (long)(await cache.GetOrLoadAsync(1, Policy, Fail, CancellationToken.None)).ValueOrThrow());
    }

    [Fact]
    public async Task Clearing_the_cache_keeps_the_results_being_read_out()
    {
        using var cache = new DataCache();
        var gate = new Gate(Orders);
        var reading = cache.GetOrLoadAsync(1, Policy, gate.Load, CancellationToken.None).AsTask();
        await gate.Reading.Task;
        cache.Clear();
        gate.Release.SetResult();
        await reading;
        Assert.Equal(0, cache.Statistics.Count);
    }

    [Fact]
    public async Task Hits_keep_a_warm_query_warm_and_the_refresh_loop_looking_at_it_does_not()
    {
        var time = new FakeTimeProvider();
        using var cache = new DataCache(null, time);
        var policy = new CachePolicy { Ttl = TimeSpan.FromMinutes(10), Refresh = TimeSpan.FromMinutes(1), IdleRefreshes = 3 };
        var loads = 0;
        ValueTask<Result<(object Value, long Size, IReadOnlyList<string> Tags)>> Load(CancellationToken _) =>
            ValueTask.FromResult<Result<(object Value, long Size, IReadOnlyList<string> Tags)>>(((object)Interlocked.Increment(ref loads), 1L, (IReadOnlyList<string>)[Orders]));

        // Not tracked until the first load; afterwards a hit needs no loader.
        Assert.False(cache.TryGetTracked(1, out _, out var lookedUp));
        Assert.False(lookedUp);
        (await cache.GetOrLoadAsync(1, policy, Load, CancellationToken.None)).ValueOrThrow();
        Assert.Equal(1, cache.WarmQueries);

        // Used every minute: refreshed every minute, for longer than the idle limit.
        for (var minute = 1; minute <= 8; minute++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            await cache.RefreshDueAsync();
            Assert.True(cache.TryGetTracked(1, out var value, out lookedUp));
            Assert.True(lookedUp);
            Assert.Equal(minute + 1, (int)value!);
        }
        Assert.Equal((8L, 8L, 1L), (cache.Refreshes, cache.Hits, cache.Misses));

        // No longer used: the loop refreshes it three more periods, then lets go of it. Its own looks are not uses.
        for (var minute = 1; minute <= 6; minute++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            await cache.RefreshDueAsync();
        }
        Assert.Equal(0, cache.WarmQueries);
        Assert.Equal((11L, 8L), (cache.Refreshes, cache.Hits));
    }

    [Fact]
    public async Task A_shielded_result_is_found_without_a_loader_and_survives_writes()
    {
        using var cache = new DataCache();
        var policy = new CachePolicy { Ttl = TimeSpan.FromMinutes(5), InvalidateOnWrite = false, Tags = ["board"] };
        var gate = new Gate(Orders);
        gate.Release.SetResult();
        (await cache.GetOrLoadAsync(1, policy, gate.Load, CancellationToken.None)).ValueOrThrow();

        cache.Invalidate([Orders]);
        Assert.True(cache.TryGetTracked(1, out var value, out _));
        Assert.Equal(0L, (long)value!);

        cache.Invalidate(["board"]);   // its own tag still drops it
        Assert.False(cache.TryGetTracked(1, out _, out var lookedUp));
        Assert.True(lookedUp);
    }

    [Fact]
    public async Task The_process_totals_keep_what_a_collected_cache_counted()
    {
        var before = DataCache.Totals();
        await CountAsync();
        var counted = DataCache.Totals();
        Assert.True(counted.Hits >= before.Hits + 3 && counted.Misses >= before.Misses + 1);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var after = DataCache.Totals();
        Assert.True(after.Hits >= counted.Hits && after.Misses >= counted.Misses, "The totals went down when a cache was collected.");

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static async Task CountAsync()
        {
            var cache = new DataCache();
            var gate = new Gate(Orders);
            gate.Release.SetResult();
            for (var i = 0; i < 4; i++) (await cache.GetOrLoadAsync(1, Policy, gate.Load, CancellationToken.None)).ValueOrThrow();
            Assert.Equal((3L, 1L), (cache.Hits, cache.Misses));
            DataCache.Totals();   // observed while alive
        }
    }

    /// <summary>
    /// A caller that missed the store, and then finds no load to join because that load just finished, takes the stored
    /// result: it does not read the database a second time.
    /// </summary>
    [Fact]
    public async Task A_miss_that_arrives_after_the_load_finished_does_not_load_again()
    {
        using var cache = new DataCache();
        var gate = new Gate(Orders);
        gate.Release.SetResult();
        Assert.Equal(0L, (long)(await cache.GetOrLoadAsync(1, Policy, gate.Load, CancellationToken.None)).ValueOrThrow());

        // lookedUp: the caller's own (earlier) look at the store was a miss.
        Assert.Equal(0L, (long)(await cache.GetOrLoadAsync(1, Policy, Fail, CancellationToken.None, lookedUp: true)).ValueOrThrow());
        Assert.Equal(1, gate.Loads);
        Assert.Equal(1L, cache.Misses);
    }
}
