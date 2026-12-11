using CL.Common.Caching;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Common.Tests;

/// <summary>Runs apart from every other test class: the stress tests here keep many threads busy, which starves timing-based tests.</summary>
[CollectionDefinition("cache-engine", DisableParallelization = true)]
public sealed class CacheEngineCollection;

[Collection("cache-engine")]
public sealed class CacheEngineTests
{
    private static readonly MemoryCacheOptions NoSweep = new() { ExpirationScanInterval = TimeSpan.Zero };

    private static CacheEntryOptions Tagged(params string[] tags) => new() { Tags = tags };

    [Fact]
    public void A_value_loaded_before_its_tag_was_removed_is_refused()
    {
        using var cache = new CacheEngine<int, string>(NoSweep);
        var load = cache.BeginLoad(["orders"]);
        var other = cache.BeginLoad(["customers"]);

        Assert.Equal(0, cache.RemoveByTags(["orders", "invoices"]));

        Assert.True(load.IsInvalidated);
        Assert.False(cache.TrySet(1, "stale", Tagged("orders"), load));
        Assert.False(cache.TryPeek(1, out _));
        // A load of another tag is not affected by that write.
        Assert.False(other.IsInvalidated);
        Assert.True(cache.TrySet(2, "fresh", Tagged("customers"), other));
        Assert.True(cache.TryGet(2, out var value));
        Assert.Equal("fresh", value);

        cache.EndLoad(load);
        cache.EndLoad(other);
    }

    [Fact]
    public void A_load_begun_without_tags_is_refused_only_for_tags_removed_while_it_ran()
    {
        using var cache = new CacheEngine<int, string>(NoSweep);
        cache.RemoveByTag("before");   // not seen: the load had not begun
        var load = cache.BeginLoad();
        Assert.False(load.SawRemoval);

        cache.RemoveByTags(["orders", "orders:7"]);
        Assert.True(load.SawRemoval);
        Assert.False(load.IsInvalidated);
        Assert.True(cache.SawRemovalOf(load, ["customers", "orders:7"]));
        Assert.False(cache.SawRemovalOf(load, ["customers", "before"]));

        Assert.False(cache.TrySet(1, "orders", Tagged("customers", "orders"), load));
        Assert.True(cache.TrySet(2, "customers", Tagged("customers", "before"), load));
        Assert.True(cache.TrySet(3, "untagged", null, load));

        cache.Clear();
        Assert.True(load.IsInvalidated);
        Assert.False(cache.TrySet(3, "untagged", null, load));
        cache.EndLoad(load);

        // Ended: later removals are not recorded any more.
        var ended = cache.BeginLoad();
        cache.EndLoad(ended);
        cache.RemoveByTag("orders");
        Assert.False(ended.SawRemoval);
    }

    [Fact]
    public void A_load_that_outlives_very_many_removals_is_refused()
    {
        using var cache = new CacheEngine<int, string>(NoSweep);
        var load = cache.BeginLoad();
        for (var i = 0; i < 5000; i++) cache.RemoveByTag("t" + i);
        Assert.True(load.IsInvalidated);
        Assert.False(cache.TrySet(1, "v", Tagged("unrelated"), load));
        cache.EndLoad(load);
    }

    [Fact]
    public void A_refused_value_leaves_the_current_entry_alone()
    {
        using var cache = new CacheEngine<int, string>(NoSweep);
        var load = cache.BeginLoad(["t"]);
        cache.RemoveByTag("t");
        cache.Set(1, "newer", Tagged("t"));

        Assert.False(cache.TrySet(1, "older", Tagged("t"), load));
        Assert.True(cache.TryGet(1, out var value));
        Assert.Equal("newer", value);
        cache.EndLoad(load);
    }

    [Fact]
    public void Clear_invalidates_every_load_and_an_ended_load_is_forgotten()
    {
        using var cache = new CacheEngine<int, string>(NoSweep);
        var cleared = cache.BeginLoad([]);
        cache.Clear();
        Assert.True(cleared.IsInvalidated);
        cache.EndLoad(cleared);

        var ended = cache.BeginLoad(["t"]);
        cache.EndLoad(ended);
        cache.EndLoad(ended);   // harmless
        cache.RemoveByTag("t");
        Assert.False(ended.IsInvalidated);

        // A load that starts after the removal is fresh.
        var after = cache.BeginLoad(["t"]);
        Assert.True(cache.TrySet(1, "v", Tagged("t"), after));
        cache.EndLoad(after);
    }

    [Fact]
    public void Peek_has_no_side_effects()
    {
        var time = new FakeTimeProvider();
        using var cache = new CacheEngine<int, int>(new MemoryCacheOptions { MaxEntries = 2, CompactionPercentage = 0, ExpirationScanInterval = TimeSpan.Zero }, time);
        cache.Set(1, 1, new CacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(10) });
        cache.Set(2, 2);

        time.Advance(TimeSpan.FromMinutes(6));
        Assert.True(cache.TryPeek(1, out _));
        Assert.Equal(new CacheStatistics(0, 0, 0, 2, 2), cache.GetStatistics());

        // Not protected from eviction by the peek: 1 is the oldest unread entry.
        cache.Set(3, 3);
        Assert.False(cache.TryPeek(1, out _));
        Assert.True(cache.TryPeek(2, out _));

        // Nor was its sliding lifetime renewed (a new entry, to look at expiry alone).
        cache.Set(4, 4, new CacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(10) });
        time.Advance(TimeSpan.FromMinutes(6));
        Assert.True(cache.TryPeek(4, out _));
        time.Advance(TimeSpan.FromMinutes(6));
        Assert.False(cache.TryPeek(4, out _));
    }

    [Fact]
    public void The_hand_spares_entries_read_since_it_last_passed_and_then_moves_on()
    {
        using var cache = new CacheEngine<int, int>(new MemoryCacheOptions { MaxEntries = 4, CompactionPercentage = 0, ExpirationScanInterval = TimeSpan.Zero });
        for (var i = 1; i <= 4; i++) cache.Set(i, i);
        Assert.True(cache.TryGet(1, out _));
        Assert.True(cache.TryGet(2, out _));

        cache.Set(5, 5);   // passes 1 and 2 (read), takes 3
        Assert.False(cache.TryPeek(3, out _));
        cache.Set(6, 6);   // the hand is past 1 and 2: takes 4
        Assert.False(cache.TryPeek(4, out _));
        cache.Set(7, 7);   // 5 and 6 were never read: 5 goes before the hand comes back to 1
        Assert.False(cache.TryPeek(5, out _));
        Assert.True(cache.TryPeek(1, out _));
        Assert.True(cache.TryPeek(2, out _));

        cache.Set(8, 8);   // 6
        cache.Set(9, 9);   // 7: as many evictions as the queue holds, so the lap is over
        cache.Set(10, 10); // 1 lost its mark on the first pass and was not read since
        Assert.False(cache.TryPeek(1, out _));
        Assert.Equal(4, cache.GetStatistics().Count);
    }

    [Fact]
    public void Eviction_takes_lower_priorities_first_and_ends_when_everything_is_read()
    {
        using var cache = new CacheEngine<int, int>(new MemoryCacheOptions { MaxEntries = 3, CompactionPercentage = 0, ExpirationScanInterval = TimeSpan.Zero });
        cache.Set(1, 1, new CacheEntryOptions { Priority = CachePriority.High });
        cache.Set(2, 2, new CacheEntryOptions { Priority = CachePriority.Normal });
        cache.Set(3, 3, new CacheEntryOptions { Priority = CachePriority.Normal });
        for (var i = 1; i <= 3; i++) Assert.True(cache.TryGet(i, out _));

        cache.Set(4, 4, new CacheEntryOptions { Priority = CachePriority.High });   // every candidate is marked: the oldest Normal goes
        Assert.False(cache.TryPeek(2, out _));
        cache.Set(5, 5, new CacheEntryOptions { Priority = CachePriority.High });
        Assert.False(cache.TryPeek(3, out _));
        cache.Set(6, 6, new CacheEntryOptions { Priority = CachePriority.NeverRemove });   // only High left: 1 was read, 4 was not
        Assert.False(cache.TryPeek(4, out _));
        Assert.True(cache.TryPeek(1, out _));
        Assert.True(cache.TryPeek(6, out _));
        Assert.Equal(3, cache.GetStatistics().Count);
    }

    [Fact]
    public void Only_pinned_entries_can_exceed_the_limit()
    {
        using var cache = new CacheEngine<int, int>(new MemoryCacheOptions { MaxEntries = 2, CompactionPercentage = 0, ExpirationScanInterval = TimeSpan.Zero });
        for (var i = 1; i <= 5; i++) cache.Set(i, i, new CacheEntryOptions { Priority = CachePriority.NeverRemove });
        Assert.Equal(5, cache.GetStatistics().Count);
        cache.Set(6, 6);   // the only removable entry is the one just added: it stays
        Assert.True(cache.TryPeek(6, out _));
        cache.Set(7, 7);
        Assert.False(cache.TryPeek(6, out _));
    }

    [Fact]
    public void An_expired_entry_found_by_a_read_does_not_take_its_replacement_with_it()
    {
        var time = new FakeTimeProvider();
        using var cache = new CacheEngine<int, string>(NoSweep, time);
        cache.Set(1, "old", new CacheEntryOptions { AbsoluteExpiration = TimeSpan.FromMinutes(1), Tags = ["t"] });
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(cache.TryGet(1, out _));
        Assert.Equal(new CacheStatistics(0, 1, 1, 0, 0), cache.GetStatistics());

        cache.Set(1, "new", Tagged("t"));
        Assert.Equal(0, cache.RemoveExpired());
        Assert.True(cache.TryGet(1, out var value));
        Assert.Equal("new", value);
        Assert.Equal(1, cache.RemoveByTag("t"));
        Assert.Equal(0, cache.GetStatistics().Count);
    }

    [Fact]
    public void The_sweep_removes_more_than_one_batch()
    {
        var time = new FakeTimeProvider();
        using var cache = new CacheEngine<int, int>(NoSweep, time);
        for (var i = 0; i < 1000; i++)
            cache.Set(i, i, new CacheEntryOptions { AbsoluteExpiration = TimeSpan.FromMinutes(i % 2 == 0 ? 1 : 10), Size = 3, Tags = ["t" + i % 7] });
        time.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(500, cache.RemoveExpired());
        Assert.Equal(new CacheStatistics(0, 0, 500, 500, 1500), cache.GetStatistics());
        Assert.Equal(71, cache.RemoveByTag("t0"));   // 143 entries carried t0, 72 of them expired
    }

    [Fact]
    public void A_sliding_lifetime_is_renewed_in_steps_of_a_sixteenth_of_the_window()
    {
        var time = new FakeTimeProvider();
        using var cache = new CacheEngine<int, int>(NoSweep, time);
        cache.Set(1, 1, new CacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(16) });

        time.Advance(TimeSpan.FromSeconds(30));   // less than a step: the stamp stays at 0:00
        Assert.True(cache.TryGet(1, out _));
        time.Advance(TimeSpan.FromMinutes(15.5) - TimeSpan.FromSeconds(1));
        Assert.True(cache.TryPeek(1, out _));
        time.Advance(TimeSpan.FromSeconds(1));    // 16:00 after the stamp
        Assert.False(cache.TryPeek(1, out _));

        cache.Set(2, 2, new CacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(16) });
        time.Advance(TimeSpan.FromMinutes(1));    // a full step: renewed
        Assert.True(cache.TryGet(2, out _));
        time.Advance(TimeSpan.FromMinutes(15.5));
        Assert.True(cache.TryPeek(2, out _));
    }

    [Fact]
    public void With_the_system_clock_lifetimes_follow_the_monotonic_ticks()
    {
        long now = 1_000_000;
        using var cache = new CacheEngine<int, int>(NoSweep, TimeProvider.System, null, () => Interlocked.Read(ref now));
        cache.Set(1, 1, new CacheEntryOptions { AbsoluteExpiration = TimeSpan.FromSeconds(5) });
        Assert.True(cache.TryGet(1, out _));
        Interlocked.Add(ref now, TimeSpan.FromSeconds(5).Ticks);
        Assert.False(cache.TryGet(1, out _));

        // And the real source: an entry lives about as long as asked (the tick count moves in steps of up to 16 ms).
        using var real = new CacheEngine<int, int>(NoSweep);
        real.Set(1, 1, new CacheEntryOptions { AbsoluteExpiration = TimeSpan.FromMilliseconds(150) });
        Assert.True(real.TryGet(1, out _));
        Thread.Sleep(400);
        Assert.False(real.TryGet(1, out _));
    }

    [Fact]
    public void Statistics_are_exact_once_the_cache_is_idle()
    {
        using var cache = new CacheEngine<int, int>(NoSweep);
        for (var i = 0; i < 100; i++) cache.Set(i, i);

        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 16 }, worker =>
        {
            for (var i = 0; i < 10_000; i++) cache.TryGet(i % 200, out _);   // every second lookup misses
        });

        Assert.Equal(new CacheStatistics(320_000, 320_000, 0, 100, 100), cache.GetStatistics());
    }

    [Fact]
    public async Task Readers_and_writers_keep_the_books_straight()
    {
        using var cache = new CacheEngine<int, int[]>(new MemoryCacheOptions { MaxEntries = 200, SizeLimit = 1500, CompactionPercentage = 0.1, ExpirationScanInterval = TimeSpan.Zero });
        using var stop = new CancellationTokenSource();
        long failures = 0;

        var readers = Enumerable.Range(0, 6).Select(r => Task.Run(() =>
        {
            var random = new Random(r);
            while (!stop.IsCancellationRequested)
            {
                var key = random.Next(400);
                // A value is always the one stored under its key, whole.
                if (cache.TryGet(key, out var value) && (value.Length != 2 || value[0] != key)) Interlocked.Increment(ref failures);
            }
        })).ToArray();

        var writers = Enumerable.Range(0, 4).Select(w => Task.Run(() =>
        {
            var random = new Random(100 + w);
            for (var i = 0; i < 60_000; i++)
            {
                var key = random.Next(400);
                switch (random.Next(12))
                {
                    case 0: cache.Remove(key); break;
                    case 1: cache.RemoveByTag("g" + key % 10); break;
                    case 2: cache.RemoveWhere(k => k % 50 == key % 50); break;
                    case 3:
                        var load = cache.BeginLoad(["g" + key % 10]);
                        cache.TrySet(key, [key, i], new CacheEntryOptions { Tags = ["g" + key % 10], Size = 1 + key % 9 }, load);
                        cache.EndLoad(load);
                        break;
                    default:
                        cache.Set(key, [key, i], new CacheEntryOptions
                        {
                            Tags = ["g" + key % 10, "h" + key % 3],
                            Size = 1 + key % 9,
                            Priority = (CachePriority)(key % 3),
                        });
                        break;
                }
            }
        })).ToArray();

        await Task.WhenAll(writers);
        await stop.CancelAsync();
        await Task.WhenAll(readers);

        Assert.Equal(0, Interlocked.Read(ref failures));
        // The totals match what is actually stored, and the limits held.
        var stats = cache.GetStatistics();
        long size = 0;
        var count = 0;
        for (var key = 0; key < 400; key++)
        {
            if (!cache.TryPeek(key, out _)) continue;
            count++;
            size += 1 + key % 9;
        }
        Assert.Equal((count, size), ((int)stats.Count, stats.Size));
        Assert.InRange(stats.Count, 0, 200);
        Assert.InRange(stats.Size, 0, 1500);

        // Every tag still leads to its entries: removing them all empties the cache.
        for (var g = 0; g < 10; g++) cache.RemoveByTag("g" + g);
        Assert.Equal(new CacheStatistics(stats.Hits, stats.Misses, stats.Evictions, 0, 0), cache.GetStatistics() with { Hits = stats.Hits, Misses = stats.Misses });
    }

    [Fact]
    public async Task A_set_racing_a_tag_removal_is_either_removed_or_stored_after_it()
    {
        using var cache = new CacheEngine<int, long>(NoSweep);
        long version = 0;
        using var stop = new CancellationTokenSource();

        // Loaders read the version, then publish it under a load token; the writer bumps the version and removes the tag.
        var loaders = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                var load = cache.BeginLoad(["t"]);
                var read = Interlocked.Read(ref version);
                cache.TrySet(1, read, Tagged("t"), load);
                cache.EndLoad(load);
            }
        })).ToArray();

        for (var i = 0; i < 50_000; i++)
        {
            var written = Interlocked.Increment(ref version);
            cache.RemoveByTag("t");
            if (cache.TryGet(1, out var seen))
                Assert.True(seen >= written, $"Version {seen} was visible after the write of version {written} removed its tag.");
        }

        await stop.CancelAsync();
        await Task.WhenAll(loaders);
    }
}
