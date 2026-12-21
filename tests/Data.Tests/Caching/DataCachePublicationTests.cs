using CL.Data.Caching;
using CodeLogic.Core.Results;
using Xunit;

namespace Data.Tests.Caching;

public sealed class DataCachePublicationTests
{
    private const string Tag = "main|table:t";

    [Fact]
    public async Task A_load_that_raced_a_write_never_becomes_visible_after_the_invalidation()
    {
        // The row's version only grows. A reader that starts after Invalidate returned must never get a version older than
        // the one that write set, however a concurrent load interleaves with the invalidation.
        var cache = new DataCache();
        var policy = CachePolicy.For(TimeSpan.FromMinutes(5));
        var key = (UInt128)42;
        long version = 0;
        using var stop = new CancellationTokenSource();

        ValueTask<Result<(object Value, long Size, IReadOnlyList<string> Tags)>> Load(CancellationToken _) =>
            ValueTask.FromResult<Result<(object Value, long Size, IReadOnlyList<string> Tags)>>(
                ((object)Interlocked.Read(ref version), 1L, (IReadOnlyList<string>)[Tag]));

        var loaders = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested) (await cache.GetOrLoadAsync(key, policy, Load, CancellationToken.None)).ValueOrThrow();
        })).ToArray();

        for (var i = 0; i < 20_000; i++)
        {
            var written = Interlocked.Increment(ref version);
            cache.Invalidate([Tag]);
            var seen = (long)(await cache.GetOrLoadAsync(key, policy, Load, CancellationToken.None)).ValueOrThrow();
            Assert.True(seen >= written, $"A reader saw version {seen} after the write of version {written} was invalidated.");
        }

        await stop.CancelAsync();
        await Task.WhenAll(loaders);
    }

    [Fact]
    public async Task One_failed_bus_delivery_does_not_skip_other_nodes()
    {
        var channel = Guid.NewGuid().ToString();
        await using var sender = new InProcessCacheBus(channel);
        await using var first = new InProcessCacheBus(channel);
        await using var second = new InProcessCacheBus(channel);
        using var cache = new DataCache();
        cache.UseBus(sender);
        int deliveries = 0;
        void Fail(IReadOnlyList<string> tags)
        {
            deliveries++;
            throw new InvalidOperationException();
        }
        first.Subscribe(Fail);
        second.Subscribe(Fail);
        cache.Invalidate([Tag]);
        Assert.Equal(2, deliveries);
    }

    [Fact]
    public void A_throwing_subscriber_does_not_fail_the_invalidation_or_silence_the_others()
    {
        var cache = new DataCache();
        var heard = 0;
        cache.Invalidated += _ => throw new InvalidOperationException("subscriber bug");
        cache.Invalidated += _ => heard++;

        cache.Invalidate([Tag]);

        Assert.Equal(1, heard);
    }
}
