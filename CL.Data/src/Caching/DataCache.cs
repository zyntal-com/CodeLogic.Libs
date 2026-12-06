using System.Collections.Concurrent;
using CL.Common.Caching;
using CL.Data.Configuration;
using CodeLogic.Core.Results;

namespace CL.Data.Caching;

/// <summary>How long a cached query result lives.</summary>
public sealed record CachePolicy
{
    /// <summary>Time to live from when the result was read (null: the cache's default).</summary>
    public TimeSpan? Ttl { get; init; }

    /// <summary>Extends the lifetime on every hit, up to <see cref="Ttl"/> from the last hit.</summary>
    public bool Sliding { get; init; }

    /// <summary>Extra tags; invalidating any of them drops the result (tables read are tagged automatically).</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>
    /// Keeps the result warm: it is read again in the background every <see cref="Refresh"/> (before it expires), so hits never
    /// wait for the database. Refreshing stops after <see cref="IdleRefreshes"/> periods without a hit. Needs the cache's
    /// refresh loop (<see cref="DataCache.RefreshDueAsync"/>, started by <see cref="DataCache.StartRefreshing"/>).
    /// </summary>
    public TimeSpan? Refresh { get; init; }

    /// <summary>Refresh periods without a hit after which a warm query is dropped (default 3).</summary>
    public int IdleRefreshes { get; init; } = 3;

    /// <summary>
    /// When false, writes to the tables the result reads do not drop it (stale-while-refresh): hits keep the current
    /// result, and the refresh loop reads it again soon after the write (with <see cref="Refresh"/>; without it the result
    /// simply lives until <see cref="Ttl"/>). For dashboards and leaderboards over tables that are written constantly,
    /// where a cold read on every write would cost more than a few seconds of staleness. Invalidating one of the
    /// policy's own <see cref="Tags"/> still drops it, and <see cref="DataCache.RefreshAsync"/> reloads it in place.
    /// Default true.
    /// </summary>
    public bool InvalidateOnWrite { get; init; } = true;

    /// <summary>A policy with the cache's default lifetime.</summary>
    public static CachePolicy Default { get; } = new();

    /// <summary>A policy living <paramref name="ttl"/>.</summary>
    public static CachePolicy For(TimeSpan ttl) => new() { Ttl = ttl };
}

/// <summary>
/// The query result cache shared by the databases that use it (<c>DatabaseOptions.Cache</c>). Results are kept as raw
/// row values and materialized fresh on every hit. Every write through CL.Data drops the results of the tables it
/// touched (after commit, inside transactions); concurrent misses for the same query run it once. Reads inside a
/// transaction never use the cache.
/// </summary>
public sealed class DataCache : IDisposable
{
    private readonly MemoryCache<UInt128> _store;
    // Loads in flight, by key and by the generation they started in: a reader that arrives after a write must not join a
    // load that read the database before that write.
    private readonly ConcurrentDictionary<(UInt128 Key, long Generation), Lazy<Task<Result<object>>>> _loading = new();
    private readonly ConcurrentDictionary<UInt128, WarmEntry> _warm = new();
    private long _generation;
    // Held while a write drops entries and while a load publishes its result, so a result read before a write can never
    // become visible after that write's invalidation has finished.
    private readonly Lock _publication = new();
    private long _hits;
    private long _misses;
    private long _refreshes;
    private IDisposable? _refreshJob;

    /// <summary>
    /// A result kept warm (<see cref="CachePolicy.Refresh"/>) or shielded from writes (<see cref="CachePolicy.InvalidateOnWrite"/>
    /// false): how to read it again, when it was last used, and the write tags it would otherwise carry.
    /// </summary>
    private sealed class WarmEntry(CachePolicy policy, Func<CancellationToken, ValueTask<Result<(object Value, long Size, IReadOnlyList<string> Tags)>>> load)
    {
        public CachePolicy Policy { get; } = policy;
        public Func<CancellationToken, ValueTask<Result<(object Value, long Size, IReadOnlyList<string> Tags)>>> Load { get; } = load;
        public long LastHit;
        public long NextRefresh;
        public int Running;
        /// <summary>Set when a write touched the result's tables (shielded entries): reload at the next loop tick.</summary>
        public int Dirty;
        /// <summary>Counts the writes to the result's tables (and drops of its tags): a reload that read before one must not pass for fresh.</summary>
        public long Writes;
        /// <summary>Tags of the last stored result (tables read plus the policy's tags).</summary>
        public volatile IReadOnlyList<string> Tags = [];
        public bool Shielded => !Policy.InvalidateOnWrite;
    }

    /// <summary>Creates a cache with <paramref name="config"/> limits (defaults when null).</summary>
    public DataCache(DataCacheConfig? config = null, TimeProvider? time = null)
    {
        Config = config ?? new DataCacheConfig();
        Time = time ?? TimeProvider.System;
        _store = new MemoryCache<UInt128>(new MemoryCacheOptions
        {
            // 0 means "no limit" in the configuration; the store expresses that as null.
            SizeLimit = Config.MaxMemoryMb > 0 ? Config.MaxMemoryMb * 1024L * 1024L : null,
            MaxEntries = Config.MaxEntries > 0 ? Config.MaxEntries : null,
        }, Time);
    }

    /// <summary>Limits and defaults.</summary>
    public DataCacheConfig Config { get; }

    /// <summary>Clock for lifetimes.</summary>
    public TimeProvider Time { get; }

    /// <summary>Results served from the cache.</summary>
    public long Hits => Interlocked.Read(ref _hits);

    /// <summary>Results read from the database.</summary>
    public long Misses => Interlocked.Read(ref _misses);

    /// <summary>Background refreshes of warm queries.</summary>
    public long Refreshes => Interlocked.Read(ref _refreshes);

    /// <summary>Queries kept warm.</summary>
    public int WarmQueries => _warm.Count;

    /// <summary>Entries, evictions and size.</summary>
    public CacheStatistics Statistics => _store.GetStatistics();

    /// <summary>Raised after tags were invalidated (the invalidation bus forwards them to other nodes).</summary>
    public event Action<IReadOnlyList<string>>? Invalidated;

    /// <summary>
    /// Links this cache to other nodes: invalidations made here are published on <paramref name="bus"/>, and invalidations
    /// published by other nodes drop the matching results here (without being published again).
    /// </summary>
    public void UseBus(ICacheInvalidationBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.Subscribe(tags => Invalidate(tags, notify: false));
        PublishTo(bus);
    }

    /// <summary>
    /// Publishes this cache's invalidations on <paramref name="bus"/> until the returned link is disposed (the host shares
    /// one bus between several caches and replaces it when its connection changes).
    /// </summary>
    internal IDisposable PublishTo(ICacheInvalidationBus bus)
    {
        Action<IReadOnlyList<string>> handler = tags => _ = PublishSafelyAsync(bus, tags);
        Invalidated += handler;
        return new BusLink(this, handler);
    }

    private sealed class BusLink(DataCache cache, Action<IReadOnlyList<string>> handler) : IDisposable
    {
        public void Dispose() => cache.Invalidated -= handler;
    }

    private static async Task PublishSafelyAsync(ICacheInvalidationBus bus, IReadOnlyList<string> tags)
    {
        try { await bus.PublishAsync(tags).ConfigureAwait(false); }
        catch { /* other nodes fall back to their TTL; the local write already succeeded */ }
    }

    /// <summary>Drops every result carrying any of <paramref name="tags"/>.</summary>
    public void Invalidate(IReadOnlyList<string> tags) => Invalidate(tags, notify: true);

    internal void Invalidate(IReadOnlyList<string> tags, bool notify)
    {
        if (tags.Count == 0) return;
        lock (_publication)
        {
            Interlocked.Increment(ref _generation);   // loads that started before this write must not store their result
            foreach (var tag in tags) _store.RemoveByTag(tag);
            foreach (var tag in WholeTableEntityTags(tags)) _store.RemoveByTag(tag);
            // Inside the lock: an explicit refresh that publishes after this point must see the write.
            MarkWritten(tags);
        }
        if (notify) Notify(tags);
    }

    // Subscribers run after the write that caused the invalidation has succeeded: one that throws must not fail that
    // write, nor keep the other subscribers (the invalidation bus) from hearing about it.
    private void Notify(IReadOnlyList<string> tags)
    {
        if (Invalidated is not { } handlers) return;
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try { handler(tags); }
            catch { /* the subscriber's own failure */ }
        }
    }

    /// <summary>
    /// For each <c>{connection}|table:{t}</c> tag that comes without any <c>{connection}|entity:{t}:...</c> tag, the
    /// <c>{connection}|entities:{t}</c> tag: a write whose rows are not known drops every key lookup of the table. A write that
    /// names its rows (update or delete by key, insert with known keys) keeps the other rows' key lookups.
    /// </summary>
    internal static IEnumerable<string> WholeTableEntityTags(IReadOnlyList<string> tags)
    {
        foreach (var tag in tags)
        {
            var at = tag.IndexOf("|table:", StringComparison.Ordinal);
            if (at < 0) continue;
            var connection = tag.AsSpan(0, at);
            var table = tag.AsSpan(at + "|table:".Length);
            var named = false;
            foreach (var other in tags)
            {
                var span = other.AsSpan();
                if (span.StartsWith(connection) && span[connection.Length..].StartsWith("|entity:")
                    && span[(connection.Length + "|entity:".Length)..].StartsWith(table)
                    && span.Length > connection.Length + "|entity:".Length + table.Length
                    && span[connection.Length + "|entity:".Length + table.Length] == ':')
                {
                    named = true;
                    break;
                }
            }
            if (!named) yield return string.Concat(connection, "|entities:", table);
        }
    }

    /// <summary>
    /// Warm results whose tables were written. Each counts the write, so a reload that read the database before it is
    /// recognized; shielded ones are also due for a reload at the next refresh tick (they keep serving meanwhile).
    /// </summary>
    private void MarkWritten(IReadOnlyList<string> tags)
    {
        if (_warm.IsEmpty) return;
        var now = Now();
        foreach (var warm in _warm.Values)
        {
            if (!Intersects(warm.Tags, tags)) continue;
            Interlocked.Increment(ref warm.Writes);
            if (!warm.Shielded) continue;
            Interlocked.Exchange(ref warm.Dirty, 1);
            Interlocked.Exchange(ref warm.NextRefresh, now);
        }
    }

    private static bool Intersects(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        foreach (var x in a)
        foreach (var y in b)
            if (string.Equals(x, y, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>
    /// Reloads, in place, the warm and shielded results carrying any of <paramref name="tags"/> (readers keep the current
    /// result until the new one is stored, so they never wait for the database), and drops the other results carrying them.
    /// Use it after changes CL.Data does not see (another process, raw SQL) or to push fresh data into a dashboard right
    /// away. Other nodes (invalidation bus) treat it as an invalidation. Returns how many results were reloaded.
    /// </summary>
    public async ValueTask<int> RefreshAsync(IReadOnlyList<string> tags, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (tags.Count == 0) return 0;

        List<(UInt128 Key, WarmEntry Warm, long Writes, object Value, long Size, IReadOnlyList<string> Tags)> fresh = [];
        foreach (var (key, warm) in _warm)
        {
            if (!Intersects(warm.Tags, tags) || Interlocked.Exchange(ref warm.Running, 1) == 1) continue;
            try
            {
                var writes = Interlocked.Read(ref warm.Writes);
                var loaded = await warm.Load(ct).ConfigureAwait(false);
                if (loaded.IsSuccess) fresh.Add((key, warm, writes, loaded.Value.Value, loaded.Value.Size, loaded.Value.Tags));
            }
            finally
            {
                Interlocked.Exchange(ref warm.Running, 0);
            }
        }

        // Drop the rest, then put the reloaded results straight back.
        var reloaded = 0;
        lock (_publication)
        {
            Interlocked.Increment(ref _generation);
            foreach (var tag in tags) _store.RemoveByTag(tag);
            foreach (var tag in WholeTableEntityTags(tags)) _store.RemoveByTag(tag);   // as Invalidate does: key lookups too
            var now = Now();
            foreach (var (key, warm, writes, value, size, resultTags) in fresh)
            {
                if (Interlocked.Read(ref warm.Writes) != writes)
                {
                    // A write to the result's tables finished while it was being read: the rows may be from before it.
                    // An ordinary result stays dropped (the next read loads it). A shielded one serves what was read, as
                    // it would have served its old result, and stays due for a reload at the next refresh tick.
                    if (!warm.Shielded) continue;
                    Store(key, warm.Policy, resultTags, value, size);
                    Interlocked.Exchange(ref warm.Dirty, 1);
                    Interlocked.Exchange(ref warm.NextRefresh, now);
                    continue;
                }
                Store(key, warm.Policy, resultTags, value, size);
                Interlocked.Exchange(ref warm.Dirty, 0);
                if (warm.Policy.Refresh is { } period) Interlocked.Exchange(ref warm.NextRefresh, now + Ticks(period));
                Interlocked.Increment(ref _refreshes);
                reloaded++;
            }
        }
        Notify(tags);
        return reloaded;
    }

    /// <summary>Drops everything.</summary>
    public void Clear()
    {
        lock (_publication)
        {
            Interlocked.Increment(ref _generation);
            _store.Clear();
        }
    }

    /// <summary>
    /// The cached value for <paramref name="key"/> under an ordinary policy (no refresh, dropped on write): the hit path,
    /// which needs no loader. After a miss, call <see cref="GetOrLoadAsync"/> with <c>lookedUp</c>.
    /// </summary>
    internal bool TryGetPlain(UInt128 key, out object? value)
    {
        if (_store.TryGet<object>(key, out var cached) && cached is not null)
        {
            Interlocked.Increment(ref _hits);
            CL.Data.Telemetry.DataTelemetry.CacheHits.Add(1);
            value = cached;
            return true;
        }
        value = null;
        return false;
    }

    /// <summary>The policy of entity-cache entries (<see cref="DataCacheConfig.EntityCacheTtlSeconds"/>), built once per setting.</summary>
    internal CachePolicy EntityPolicy
    {
        get
        {
            var ttl = TimeSpan.FromSeconds(Config.EntityCacheTtlSeconds);
            var policy = _entityPolicy;
            if (policy is null || policy.Ttl != ttl) _entityPolicy = policy = CachePolicy.For(ttl);
            return policy;
        }
    }

    private CachePolicy? _entityPolicy;

    /// <summary>The cached value for <paramref name="key"/>, or the result of <paramref name="load"/> (stored when it succeeds).</summary>
    /// <remarks>
    /// <paramref name="load"/> also returns the result's tags, so they are only computed on a miss. <paramref name="lookedUp"/>
    /// says the caller just missed in <see cref="TryGetPlain"/>, so the store is not asked (or counted) twice.
    /// </remarks>
    internal async ValueTask<Result<object>> GetOrLoadAsync(UInt128 key, CachePolicy policy,
        Func<CancellationToken, ValueTask<Result<(object Value, long Size, IReadOnlyList<string> Tags)>>> load, CancellationToken ct, Action<bool>? hit = null,
        bool lookedUp = false)
    {
        if (policy.Refresh is not null || !policy.InvalidateOnWrite)
        {
            var warm = _warm.GetOrAdd(key, _ => new WarmEntry(policy, load)
            {
                NextRefresh = policy.Refresh is { } period ? Now() + Ticks(period) : long.MaxValue,
            });
            Interlocked.Exchange(ref warm.LastHit, Now());
        }

        if (!lookedUp && _store.TryGet<object>(key, out var cached) && cached is not null)
        {
            Interlocked.Increment(ref _hits);
            CL.Data.Telemetry.DataTelemetry.CacheHits.Add(1);
            hit?.Invoke(true);
            return Result<object>.Success(cached);
        }

        hit?.Invoke(false);
        while (true)
        {
            var generation = Interlocked.Read(ref _generation);
            var flight = (key, generation);
            var own = new Lazy<Task<Result<object>>>(() => LoadAsync(key, generation, policy, () => load(ct)));
            var loader = _loading.GetOrAdd(flight, own);
            Result<object> result;
            try
            {
                // The shared load runs with the token of the caller that started it. A caller only observes its own
                // cancellation: it stops waiting when its own token is cancelled, whatever the load does.
                result = await loader.Value.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return CL.Data.Errors.DataErrors.Cancelled();
            }
            finally
            {
                // A waiter that gave up leaves a load that is still running in place for the others.
                if (ReferenceEquals(loader, own) || loader.Value.IsCompleted)
                    _loading.TryRemove(new KeyValuePair<(UInt128, long), Lazy<Task<Result<object>>>>(flight, loader));
            }

            // Another caller's load, cancelled by that caller's token: this caller was not cancelled, so it loads again
            // (as the owner of a new load, or joining one that is not cancelled).
            if (result.IsFailure && !ReferenceEquals(loader, own) && !ct.IsCancellationRequested
                && result.Error!.Code == CL.Data.Errors.DataErrors.CancelledCode)
                continue;
            return result;
        }
    }

    private async Task<Result<object>> LoadAsync(UInt128 key, long generation, CachePolicy policy,
        Func<ValueTask<Result<(object Value, long Size, IReadOnlyList<string> Tags)>>> load)
    {
        Interlocked.Increment(ref _misses);
        CL.Data.Telemetry.DataTelemetry.CacheMisses.Add(1);
        var loaded = await load().ConfigureAwait(false);
        if (loaded.IsFailure) return loaded.Error!;

        var (value, size, tags) = loaded.Value;
        // A shielded result is stored even when a write raced the load: the write marked it for a reload anyway.
        lock (_publication)
        {
            if (!policy.InvalidateOnWrite || Interlocked.Read(ref _generation) == generation) Store(key, policy, tags, value, size);
        }
        return Result<object>.Success(value);
    }

    private void Store(UInt128 key, CachePolicy policy, IReadOnlyList<string> tags, object value, long size)
    {
        var ttl = policy.Ttl ?? TimeSpan.FromSeconds(Config.DefaultTtlSeconds);
        if (policy.Refresh is { } refresh && refresh * 2 > ttl) ttl = refresh * 2;   // a warm entry outlives its refresh period
        IReadOnlyList<string> allTags = [.. tags, .. policy.Tags];
        if (_warm.TryGetValue(key, out var warm)) warm.Tags = allTags;
        _store.Set(key, value, new CacheEntryOptions
        {
            AbsoluteExpiration = policy.Sliding ? null : ttl,
            SlidingExpiration = policy.Sliding ? ttl : null,
            // Shielded results carry only the policy's own tags in the store: writes (table/entity/connection tags) mark
            // them for a reload instead of dropping them.
            Tags = policy.InvalidateOnWrite ? allTags : policy.Tags,
            Size = Math.Max(1, size),
        });
    }

    // Warm-query timing follows GetUtcNow (like entry expiry), so test clocks that move only the wall clock work.
    private long Now() => Time.GetUtcNow().UtcTicks;

    private static long Ticks(TimeSpan span) => span.Ticks;

    /// <summary>
    /// Refreshes warm queries whose refresh time has come and drops the ones idle for too long. Called by the refresh loop
    /// (<see cref="StartRefreshing"/>); call it yourself from your own scheduler if you prefer. Returns how many were refreshed.
    /// </summary>
    public async ValueTask<int> RefreshDueAsync(CancellationToken ct = default)
    {
        var now = Now();
        var refreshed = 0;
        foreach (var (key, warm) in _warm)
        {
            if (warm.Policy.Refresh is { } refresh)
            {
                if (now - Interlocked.Read(ref warm.LastHit) > Ticks(refresh) * Math.Max(1, warm.Policy.IdleRefreshes))
                {
                    _warm.TryRemove(key, out _);
                    continue;
                }
            }
            else if (!_store.TryGet<object>(key, out _))
            {
                // Shielded without a refresh period: tracked only while its result is cached.
                _warm.TryRemove(key, out _);
                continue;
            }
            else if (Volatile.Read(ref warm.Dirty) == 0)
            {
                continue;   // reloaded only after a write
            }

            if (now < Interlocked.Read(ref warm.NextRefresh) || Interlocked.Exchange(ref warm.Running, 1) == 1) continue;
            try
            {
                var generation = Interlocked.Read(ref _generation);
                Interlocked.Exchange(ref warm.Dirty, 0);   // a write during the load marks it again
                var loaded = await warm.Load(ct).ConfigureAwait(false);
                var stored = false;
                if (loaded.IsSuccess)
                {
                    lock (_publication)
                    {
                        if (warm.Shielded || Interlocked.Read(ref _generation) == generation)
                        {
                            Store(key, warm.Policy, loaded.Value.Tags, loaded.Value.Value, loaded.Value.Size);
                            stored = true;
                        }
                    }
                }
                if (stored)
                {
                    Interlocked.Increment(ref _refreshes);
                    refreshed++;
                }
                var next = warm.Policy.Refresh is { } period ? Now() + Ticks(period) : long.MaxValue;
                // Written again while loading: come back at the next tick rather than a full period later.
                Interlocked.Exchange(ref warm.NextRefresh, Volatile.Read(ref warm.Dirty) == 1 ? Now() : next);
            }
            finally
            {
                Interlocked.Exchange(ref warm.Running, 0);
            }
        }
        return refreshed;
    }

    /// <summary>
    /// Runs <see cref="RefreshDueAsync"/> on <paramref name="scheduler"/> every <paramref name="interval"/> (default one second).
    /// A failing refresh is reported through the scheduler and leaves the cached value in place.
    /// </summary>
    public void StartRefreshing(CL.Data.Execution.DataScheduler scheduler, TimeSpan? interval = null)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        _refreshJob?.Dispose();
        var handle = scheduler.Every("cache-refresh-" + GetHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture),
            interval ?? TimeSpan.FromSeconds(1), async ct => await RefreshDueAsync(ct).ConfigureAwait(false));
        _refreshJob = handle as IDisposable;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _refreshJob?.Dispose();
        _store.Dispose();
    }
}
