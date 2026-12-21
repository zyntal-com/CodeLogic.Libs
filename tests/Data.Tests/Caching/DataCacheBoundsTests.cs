using CL.Data.Caching;
using CL.Data.Configuration;
using CodeLogic.Core.Results;

namespace Data.Tests.Caching;

public class DataCacheBoundsTests
{
    private sealed class Opaque(int value)
    {
        public int Value => value;
    }

    private sealed record Described(int Value);

    private static Func<CancellationToken, ValueTask<Result<(object Value, long Size, IReadOnlyList<string> Tags)>>> Load(Func<object> value, long size) =>
        _ => ValueTask.FromResult(Result<(object, long, IReadOnlyList<string>)>.Success((value(), size, (IReadOnlyList<string>)[])));

    [Fact]
    public async Task A_result_over_the_entry_limit_is_returned_but_not_kept()
    {
        using var cache = new DataCache(new DataCacheConfig { MaxEntryKb = 1 });
        var loads = 0;
        for (var i = 0; i < 2; i++)
            Assert.Equal("big", (await cache.GetOrLoadAsync(1, CachePolicy.Default, Load(() => { loads++; return "big"; }, 5000), CancellationToken.None)).ValueOrThrow());
        Assert.Equal(2, loads);

        loads = 0;
        for (var i = 0; i < 2; i++)
            Assert.Equal("small", (await cache.GetOrLoadAsync(2, CachePolicy.Default, Load(() => { loads++; return "small"; }, 500), CancellationToken.None)).ValueOrThrow());
        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task The_warm_set_is_bounded_and_the_overflow_is_cached_plainly()
    {
        using var cache = new DataCache(new DataCacheConfig { MaxWarmQueries = 2 });
        var warm = new CachePolicy { Ttl = TimeSpan.FromMinutes(1), Refresh = TimeSpan.FromSeconds(30) };
        var loads = 0;
        for (var key = 1; key <= 5; key++)
            (await cache.GetOrLoadAsync(key, warm, Load(() => { loads++; return "v"; }, 10), CancellationToken.None)).ValueOrThrow();
        Assert.Equal(2, cache.WarmQueries);
        Assert.Equal(5, loads);
        // The overflow is still cached: a second read is a hit.
        (await cache.GetOrLoadAsync(5, warm, Load(() => { loads++; return "v"; }, 10), CancellationToken.None)).ValueOrThrow();
        Assert.Equal(5, loads);
    }

    [Fact]
    public void A_parameter_that_cannot_describe_itself_never_shares_a_key()
    {
        // The inherited ToString prints the type name: two different values would otherwise get one cached result.
        Assert.NotEqual(CacheKeyWriter.Of(new Opaque(1)), CacheKeyWriter.Of(new Opaque(2)));
        var same = new Opaque(1);
        Assert.NotEqual(CacheKeyWriter.Of(same), CacheKeyWriter.Of(same));   // fails closed: no hit at all
        Assert.Equal(CacheKeyWriter.Of(new Described(1)), CacheKeyWriter.Of(new Described(1)));
        Assert.NotEqual(CacheKeyWriter.Of(new Described(1)), CacheKeyWriter.Of(new Described(2)));
    }

    [Fact]
    public async Task Usage_reports_what_the_caches_hold()
    {
        using var cache = new DataCache(new DataCacheConfig());
        var before = DataCache.Usage();
        (await cache.GetOrLoadAsync(7, CachePolicy.Default, Load(() => "v", 2048), CancellationToken.None)).ValueOrThrow();
        var after = DataCache.Usage();
        Assert.True(after.Entries >= 1 && after.Bytes >= 2048, $"{before} -> {after}");
    }
}
