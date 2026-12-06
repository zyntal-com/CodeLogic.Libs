using System.Collections.Concurrent;

namespace CL.Common.Caching;

/// <summary>
/// A registration for a value that is being produced outside the cache (a database read, say), so that a value read
/// before an invalidation can never become visible after it: <see cref="CacheEngine{TKey, TValue}.TrySet"/> refuses the
/// value when a tag it depends on was removed, or the cache was cleared, after the load began.
/// <list type="bullet">
/// <item>Begun with tags: the load depends on exactly those tags.</item>
/// <item>Begun without: the tags are not known until the value is (they come with it). The load then records every tag
/// removed while it runs, and the value is refused when it carries one of them.</item>
/// </list>
/// </summary>
internal sealed class CacheLoad
{
    private const int MaxRecorded = 4096;

    private readonly HashSet<string>? _removed;
    private volatile bool _invalidated;
    private volatile bool _sawRemoval;

    internal CacheLoad(string[]? tags)
    {
        Tags = tags ?? [];
        if (tags is null) _removed = new HashSet<string>(StringComparer.Ordinal);
    }

    /// <summary>The tags whose removal invalidates this load (empty for a recording load).</summary>
    internal string[] Tags { get; }

    /// <summary>True for a load begun without tags.</summary>
    internal bool Recording => _removed is not null;

    /// <summary>True once the value can no longer be stored whatever its tags (a tag of the load removed, or the cache cleared).</summary>
    public bool IsInvalidated => _invalidated;

    /// <summary>
    /// True once any removal that might concern this load happened. For a recording load that is any tag removal at all:
    /// a caller that arrives afterwards cannot know whether the value being loaded predates it, and must load its own.
    /// </summary>
    public bool SawRemoval => _sawRemoval;

    internal void Invalidate()
    {
        _sawRemoval = true;
        _invalidated = true;
    }

    /// <summary>Notes a removed tag (cache lock held). A load that outlives very many removals gives up on telling them apart.</summary>
    internal void Record(string tag)
    {
        _sawRemoval = true;
        if (_removed!.Count >= MaxRecorded) _invalidated = true;
        else _removed.Add(tag);
    }

    /// <summary>Whether <paramref name="tag"/> was removed since the load began (cache lock held).</summary>
    internal bool Removed(string tag) => _invalidated || (_removed is not null && _removed.Contains(tag));
}

/// <summary>
/// The store behind <see cref="MemoryCache{TKey}"/>, with typed values.
/// <list type="bullet">
/// <item>Reads take no lock: a hit on an entry that was read before writes nothing shared except a per-thread counter cell.</item>
/// <item>Every change (set, remove, eviction, tag index) runs under one writer lock.</item>
/// <item>Eviction is SIEVE per priority: a read sets one bit; a full cache drops the oldest entries that were not read
/// since they were last considered, lowest priority first.</item>
/// <item>With <see cref="TimeProvider.System"/> lifetimes follow the monotonic millisecond tick count; any other provider
/// is asked for the time directly (exact with a fake clock).</item>
/// </list>
/// </summary>
/// <remarks>
/// CL.Data uses this type directly (friend assembly). CodeLogic.Data accepts any later CodeLogic.Common of the same major
/// version, so the members it calls are a binary contract: add members, never change or remove one.
/// </remarks>
/// <typeparam name="TKey">The key type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
internal sealed class CacheEngine<TKey, TValue> : IDisposable where TKey : notnull
{
    private const int SweepBatch = 256;
    private const int CounterStride = 16;   // 128 bytes between the cells of two threads

    private readonly ConcurrentDictionary<TKey, Entry> _map;
    private readonly Lock _sync = new();
    private readonly Dictionary<string, HashSet<Entry>> _tags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<CacheLoad>> _loads = new(StringComparer.Ordinal);
    private readonly HashSet<CacheLoad> _allLoads = [];
    private readonly List<CacheLoad> _recordingLoads = [];
    private readonly EvictionQueue[] _queues = [new(), new(), new()];
    private readonly MemoryCacheOptions _options;
    private readonly TimeProvider _time;
    private readonly Func<long>? _ticks;
    private readonly bool _coarseClock;
    private readonly long[] _counters;
    private readonly int _counterMask;
    private readonly ScanState? _scan;
    private long _evictions, _size;
    private int _count, _setsSinceExpiryScan;

    /// <summary>Creates a store.</summary>
    /// <param name="options">Limits and sweep interval; null uses the defaults.</param>
    /// <param name="timeProvider">Clock and timer source; null uses <see cref="TimeProvider.System"/>.</param>
    /// <param name="comparer">Key comparer; null uses the default equality comparer.</param>
    /// <param name="ticks">Replaces the monotonic tick source used with <see cref="TimeProvider.System"/> (tests).</param>
    public CacheEngine(MemoryCacheOptions? options = null, TimeProvider? timeProvider = null, IEqualityComparer<TKey>? comparer = null,
        Func<long>? ticks = null)
    {
        _options = options ?? new MemoryCacheOptions();
        if (_options.SizeLimit is <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "SizeLimit must be positive.");
        if (_options.MaxEntries is <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxEntries must be positive.");
        if (_options.CompactionPercentage is < 0 or >= 1 || double.IsNaN(_options.CompactionPercentage))
            throw new ArgumentOutOfRangeException(nameof(options), "CompactionPercentage must be at least 0 and below 1.");
        if (_options.ExpirationScanInterval < TimeSpan.Zero && _options.ExpirationScanInterval != Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(options), "ExpirationScanInterval must not be negative.");

        _time = timeProvider ?? TimeProvider.System;
        _ticks = ticks;
        _coarseClock = ticks is null && ReferenceEquals(_time, TimeProvider.System);
        _map = new ConcurrentDictionary<TKey, Entry>(comparer);

        var cells = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(Environment.ProcessorCount * 2, 2, 128));
        _counterMask = cells - 1;
        _counters = new long[(cells + 2) * CounterStride];

        var interval = _options.ExpirationScanInterval;
        if (interval > TimeSpan.Zero)
        {
            // The timer holds the store only weakly, so a cache that is never disposed can still be collected.
            _scan = new ScanState(new WeakReference<CacheEngine<TKey, TValue>>(this));
            _scan.Timer = _time.CreateTimer(static state => ((ScanState)state!).Tick(), _scan, interval, interval);
        }
    }

    /// <summary>Key comparer.</summary>
    public IEqualityComparer<TKey> Comparer => _map.Comparer;

    /// <summary>Lookups that returned a value.</summary>
    public long Hits => SumCounters(0);

    /// <summary>Lookups that found nothing.</summary>
    public long Misses => SumCounters(1);

    // ── Reads (no lock) ─────────────────────────────────────────────────────

    /// <summary>The value of <paramref name="key"/>; counts a hit or a miss.</summary>
    public bool TryGet(TKey key, out TValue value)
    {
        if (_map.TryGetValue(key, out var entry) && Read(entry, out value))
        {
            CountHit();
            return true;
        }
        CountMiss();
        value = default!;
        return false;
    }

    /// <summary>
    /// The value of <paramref name="key"/> as a read (it renews a sliding lifetime and protects the entry from eviction)
    /// that is not counted; the caller reports the outcome with <see cref="CountHit"/> or <see cref="CountMiss"/>.
    /// </summary>
    public bool TryRead(TKey key, out TValue value)
    {
        if (_map.TryGetValue(key, out var entry))
            return Read(entry, out value);
        value = default!;
        return false;
    }

    /// <summary><see cref="TryRead(TKey, out TValue)"/> through an alternate key (a span over a string key).</summary>
    public bool TryRead<TAlternate>(ConcurrentDictionary<TKey, Entry>.AlternateLookup<TAlternate> lookup, TAlternate key, out TValue value)
        where TAlternate : notnull, allows ref struct
    {
        if (lookup.TryGetValue(key, out var entry))
            return Read(entry, out value);
        value = default!;
        return false;
    }

    /// <summary>An alternate-key view of the entries for <see cref="TryRead{TAlternate}"/>.</summary>
    public ConcurrentDictionary<TKey, Entry>.AlternateLookup<TAlternate> GetAlternateLookup<TAlternate>()
        where TAlternate : notnull, allows ref struct => _map.GetAlternateLookup<TAlternate>();

    /// <summary>
    /// The value of <paramref name="key"/> without any side effect: not counted, no sliding renewal, no protection from
    /// eviction. For maintenance code that must not keep an entry alive by looking at it.
    /// </summary>
    public bool TryPeek(TKey key, out TValue value)
    {
        if (_map.TryGetValue(key, out var entry) && !entry.IsExpired(Now()))
        {
            value = entry.Value;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>Counts a hit (see <see cref="TryRead(TKey, out TValue)"/>).</summary>
    public void CountHit() => Interlocked.Increment(ref _counters[((Environment.CurrentManagedThreadId & _counterMask) + 1) * CounterStride]);

    /// <summary>Counts a miss (see <see cref="TryRead(TKey, out TValue)"/>).</summary>
    public void CountMiss() => Interlocked.Increment(ref _counters[((Environment.CurrentManagedThreadId & _counterMask) + 1) * CounterStride + 1]);

    private bool Read(Entry entry, out TValue value)
    {
        var now = Now();
        if (entry.IsExpired(now))
        {
            Expire(entry);
            value = default!;
            return false;
        }

        // Written only when it changes something, so entries that are read all the time stay read-only for every core.
        if (!entry.Visited) entry.Visited = true;
        if (entry.SlidingTicks > 0 && now - Volatile.Read(ref entry.LastAccess) >= entry.SlidingStep)
            Volatile.Write(ref entry.LastAccess, now);
        value = entry.Value;
        return true;
    }

    /// <summary>Removes an entry found expired by a read, unless a writer is busy (the sweep or a later read gets it).</summary>
    private void Expire(Entry entry)
    {
        if (!_sync.TryEnter()) return;
        try
        {
            if (Take(entry)) _evictions++;
        }
        finally
        {
            _sync.Exit();
        }
    }

    // ── Writes (one lock) ───────────────────────────────────────────────────

    /// <summary>Stores a value, replacing any entry of <paramref name="key"/>. False when it is larger than the whole cache.</summary>
    public bool Set(TKey key, TValue value, CacheEntryOptions? options = null) => Store(key, value, options, null);

    /// <summary>
    /// Stores a value produced by <paramref name="load"/>, unless a tag it depends on was removed (or the cache cleared)
    /// since the load began: then nothing changes and the result is false. See <see cref="CacheLoad"/>.
    /// </summary>
    public bool TrySet(TKey key, TValue value, CacheEntryOptions? options, CacheLoad load)
    {
        ArgumentNullException.ThrowIfNull(load);
        return Store(key, value, options, load);
    }

    private bool Store(TKey key, TValue value, CacheEntryOptions? options, CacheLoad? load)
    {
        ValidateEntryOptions(options);
        var size = options?.Size ?? 1;
        var now = Now();
        var sliding = options?.SlidingExpiration?.Ticks ?? 0;
        var entry = new Entry(key, value)
        {
            AbsoluteExpiry = options?.AbsoluteExpiration is { } absolute ? now + absolute.Ticks : long.MaxValue,
            SlidingTicks = sliding,
            SlidingStep = sliding / 16,
            LastAccess = now,
            Size = size,
            Priority = options?.Priority ?? CachePriority.Normal,
            Tags = options?.Tags is { Count: > 0 } tags ? [.. tags.Distinct(StringComparer.Ordinal)] : null,
        };

        lock (_sync)
        {
            if (load is not null && (load.IsInvalidated || (load.Recording && entry.Tags is { } carried && AnyRemoved(load, carried))))
                return false;

            if (_options.SizeLimit is { } limit && size > limit)
            {
                // Larger than the whole cache: it could never stay. The entry it would have replaced goes too.
                if (_map.TryGetValue(key, out var stale)) Take(stale);
                return false;
            }

            // Swapped in one step, so a concurrent reader sees the old value or the new one, never a gap.
            if (_map.TryGetValue(key, out var previous))
            {
                _map[key] = entry;
                Unlink(previous);
            }
            else
            {
                _map[key] = entry;
            }
            Link(entry);

            _setsSinceExpiryScan++;
            if (IsOverLimit())
                Compact(entry, now);
            return true;
        }
    }

    /// <summary>
    /// Registers a value that is about to be produced and whose tags are only known with it; see <see cref="CacheLoad"/>.
    /// End it with <see cref="EndLoad"/>.
    /// </summary>
    public CacheLoad BeginLoad()
    {
        var load = new CacheLoad(null);
        lock (_sync)
        {
            _allLoads.Add(load);
            _recordingLoads.Add(load);
        }
        return load;
    }

    /// <summary>Whether any of <paramref name="tags"/> was removed (or the cache cleared) since <paramref name="load"/> began.</summary>
    public bool SawRemovalOf(CacheLoad load, IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(tags);
        if (!load.SawRemoval) return false;
        lock (_sync)
        {
            if (load.IsInvalidated) return true;
            if (!load.Recording) return false;
            for (var i = 0; i < tags.Count; i++)
                if (load.Removed(tags[i])) return true;
            return false;
        }
    }

    private static bool AnyRemoved(CacheLoad load, string[] tags)
    {
        foreach (var tag in tags)
            if (load.Removed(tag)) return true;
        return false;
    }

    /// <summary>Registers a value that is about to be produced; see <see cref="CacheLoad"/>. End it with <see cref="EndLoad"/>.</summary>
    public CacheLoad BeginLoad(IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        var load = new CacheLoad([.. tags]);
        lock (_sync)
        {
            _allLoads.Add(load);
            foreach (var tag in load.Tags)
            {
                if (!_loads.TryGetValue(tag, out var list))
                    _loads.Add(tag, list = []);
                list.Add(load);
            }
        }
        return load;
    }

    /// <summary>Forgets a load registered with <see cref="BeginLoad()"/> (whether or not its value was stored).</summary>
    public void EndLoad(CacheLoad load)
    {
        ArgumentNullException.ThrowIfNull(load);
        lock (_sync)
        {
            if (!_allLoads.Remove(load)) return;
            if (load.Recording) _recordingLoads.Remove(load);
            foreach (var tag in load.Tags)
            {
                if (_loads.TryGetValue(tag, out var list) && list.Remove(load) && list.Count == 0)
                    _loads.Remove(tag);
            }
        }
    }

    /// <summary>Removes the entry of <paramref name="key"/>.</summary>
    public bool Remove(TKey key)
    {
        lock (_sync)
            return _map.TryGetValue(key, out var entry) && Take(entry);
    }

    /// <summary>Removes the entries carrying <paramref name="tag"/> and invalidates the loads registered for it.</summary>
    public int RemoveByTag(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        lock (_sync)
            return RemoveTag(tag);
    }

    /// <summary>
    /// Removes the entries carrying any of <paramref name="tags"/> and invalidates the loads registered for them, as one
    /// step: no reader or load can observe some of the tags removed and others not.
    /// </summary>
    public int RemoveByTags(IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        var removed = 0;
        lock (_sync)
        {
            for (var i = 0; i < tags.Count; i++)
                removed += RemoveTag(tags[i]);
        }
        return removed;
    }

    /// <summary>Removes the entries whose key matches <paramref name="predicate"/>.</summary>
    public int RemoveWhere(Func<TKey, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var removed = 0;
        lock (_sync)
        {
            foreach (var pair in _map)
            {
                if (predicate(pair.Key) && Take(pair.Value))
                    removed++;
            }
        }
        return removed;
    }

    /// <summary>Removes everything and invalidates every registered load.</summary>
    public void Clear()
    {
        lock (_sync)
        {
            _map.Clear();
            _tags.Clear();
            foreach (var queue in _queues) queue.Clear();
            _size = 0;
            _count = 0;
            foreach (var load in _allLoads) load.Invalidate();
        }
    }

    /// <summary>Removes every expired entry now (the periodic sweep calls this). Returns how many.</summary>
    public int RemoveExpired()
    {
        // Found without the lock, removed under it a batch at a time, so readers and writers are never held for long.
        var now = Now();
        List<Entry>? expired = null;
        foreach (var pair in _map)
        {
            if (pair.Value.IsExpired(now))
                (expired ??= []).Add(pair.Value);
        }
        if (expired is null)
            return 0;

        var removed = 0;
        for (var start = 0; start < expired.Count; start += SweepBatch)
        {
            lock (_sync)
            {
                var end = Math.Min(expired.Count, start + SweepBatch);
                for (var i = start; i < end; i++)
                {
                    if (Take(expired[i]))
                    {
                        _evictions++;
                        removed++;
                    }
                }
            }
        }
        return removed;
    }

    /// <summary>Hits, misses, evictions, entries and total size. Exact when nothing else is using the cache.</summary>
    public CacheStatistics GetStatistics()
    {
        lock (_sync)
            return new CacheStatistics(Hits, Misses, _evictions, _count, _size);
    }

    /// <summary>Stops the background sweep. The store stays usable; expired entries are then removed only when read.</summary>
    public void Dispose() => _scan?.Timer?.Dispose();

    // ── Internals (lock held unless noted) ──────────────────────────────────

    private long Now() =>
        _coarseClock ? Environment.TickCount64 * TimeSpan.TicksPerMillisecond
        : _ticks is { } ticks ? ticks()
        : _time.GetUtcNow().UtcTicks;

    private long SumCounters(int offset)
    {
        long sum = 0;
        for (var cell = 0; cell <= _counterMask; cell++)
            sum += Interlocked.Read(ref _counters[(cell + 1) * CounterStride + offset]);
        return sum;
    }

    private static void ValidateEntryOptions(CacheEntryOptions? options)
    {
        if (options is null)
            return;
        if (options.AbsoluteExpiration is { } absolute && absolute <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "AbsoluteExpiration must be positive.");
        if (options.SlidingExpiration is { } sliding && sliding <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "SlidingExpiration must be positive.");
        if (options.Size < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Size must not be negative.");
    }

    private int RemoveTag(string tag)
    {
        if (_loads.TryGetValue(tag, out var loads))
        {
            foreach (var load in loads) load.Invalidate();
        }
        foreach (var load in _recordingLoads) load.Record(tag);
        if (!_tags.TryGetValue(tag, out var entries))
            return 0;

        var removed = 0;
        foreach (var entry in entries.ToArray())   // Take edits the set
        {
            if (Take(entry)) removed++;
        }
        return removed;
    }

    /// <summary>Removes exactly this entry (not a replacement stored under the same key since).</summary>
    private bool Take(Entry entry)
    {
        if (!_map.TryRemove(new KeyValuePair<TKey, Entry>(entry.Key, entry)))
            return false;
        Unlink(entry);
        return true;
    }

    private void Link(Entry entry)
    {
        _size += entry.Size;
        _count++;
        if (entry.Tags is { } tags)
        {
            foreach (var tag in tags)
            {
                if (!_tags.TryGetValue(tag, out var entries))
                    _tags.Add(tag, entries = []);
                entries.Add(entry);
            }
        }
        if (entry.Priority != CachePriority.NeverRemove)
            _queues[(int)entry.Priority].Push(entry);
    }

    private void Unlink(Entry entry)
    {
        _size -= entry.Size;
        _count--;
        if (entry.Tags is { } tags)
        {
            foreach (var tag in tags)
            {
                if (_tags.TryGetValue(tag, out var entries) && entries.Remove(entry) && entries.Count == 0)
                    _tags.Remove(tag);
            }
        }
        if (entry.Priority != CachePriority.NeverRemove)
            _queues[(int)entry.Priority].Remove(entry);
    }

    private bool IsOverLimit() =>
        (_options.SizeLimit is { } sizeLimit && _size > sizeLimit)
        || (_options.MaxEntries is { } maxEntries && _count > maxEntries);

    /// <summary>Evicts down to the compaction target, sparing <paramref name="justAdded"/>.</summary>
    private void Compact(Entry justAdded, long now)
    {
        // Expired entries go first, but looking for them reads every entry: do that at most once per 1/32 of the cache
        // stored, so a cache that compacts on every set (CompactionPercentage 0) does not scan itself each time.
        if (_setsSinceExpiryScan >= Math.Max(16, _count / 32))
        {
            _setsSinceExpiryScan = 0;
            foreach (var pair in _map)
            {
                if (pair.Value.IsExpired(now) && Take(pair.Value))
                    _evictions++;
            }
            if (!IsOverLimit())
                return;
        }

        var keep = 1 - _options.CompactionPercentage;
        var targetSize = _options.SizeLimit is { } sizeLimit ? (long)(sizeLimit * keep) : long.MaxValue;
        var targetCount = _options.MaxEntries is { } maxEntries ? (int)(maxEntries * keep) : int.MaxValue;

        foreach (var queue in _queues)   // Low, Normal, High
        {
            while (_size > targetSize || _count > targetCount)
            {
                if (queue.Victim(justAdded, now) is not { } victim)
                    break;
                Take(victim);
                _evictions++;
            }
        }
    }

    /// <summary>A stored value with its lifetime and eviction state.</summary>
    internal sealed class Entry(TKey key, TValue value)
    {
        public readonly TKey Key = key;
        public readonly TValue Value = value;
        public long AbsoluteExpiry;
        public long SlidingTicks;
        /// <summary>The sliding stamp is rewritten at most once per this long (1/16 of the window).</summary>
        public long SlidingStep;
        public long Size;
        public CachePriority Priority;
        public string[]? Tags;
        /// <summary>Neighbours in the eviction queue: <see cref="Newer"/> towards the most recently stored.</summary>
        public Entry? Newer, Older;
        public long LastAccess;
        /// <summary>Set by reads, cleared when the eviction hand passes.</summary>
        public bool Visited;

        public bool IsExpired(long now) =>
            now >= AbsoluteExpiry || (SlidingTicks > 0 && now - Volatile.Read(ref LastAccess) >= SlidingTicks);
    }

    /// <summary>The entries of one priority, oldest to newest, with the SIEVE hand.</summary>
    private sealed class EvictionQueue
    {
        private Entry? _newest, _oldest, _hand;
        private int _count, _takenThisLap;

        public void Push(Entry entry)
        {
            entry.Older = _newest;
            entry.Newer = null;
            if (_newest is not null) _newest.Newer = entry;
            _newest = entry;
            _oldest ??= entry;
            _count++;
        }

        public void Remove(Entry entry)
        {
            if (ReferenceEquals(_hand, entry)) _hand = entry.Newer;
            if (entry.Older is not null) entry.Older.Newer = entry.Newer; else _oldest = entry.Newer;
            if (entry.Newer is not null) entry.Newer.Older = entry.Older; else _newest = entry.Older;
            entry.Newer = entry.Older = null;
            _count--;
        }

        public void Clear()
        {
            _newest = _oldest = _hand = null;
            _count = _takenThisLap = 0;
        }

        /// <summary>
        /// The next entry to evict: from the hand towards the newest, the first one that was not read since the hand last
        /// passed it (or that expired). Entries passed lose their mark. Null when only <paramref name="spare"/> is left.
        /// </summary>
        /// <remarks>
        /// Plain SIEVE lets the hand trail the newest entry for as long as new entries are never read, so entries it spared
        /// once would stay however long ago they were read. Here a lap also ends after as many evictions as the queue holds.
        /// </remarks>
        public Entry? Victim(Entry spare, long now)
        {
            if (_count == 0 || (_count == 1 && ReferenceEquals(_oldest, spare)))
                return null;

            // Readers set marks while this runs; after two laps the hand takes what it finds, so it always ends.
            var steps = _count * 2 + 2;
            var entry = _hand ?? _oldest;
            while (true)
            {
                if (entry is null)
                {
                    entry = _oldest!;   // past the newest: start again at the oldest
                    _takenThisLap = 0;
                }
                if (!ReferenceEquals(entry, spare))
                {
                    if (!entry.Visited || steps <= 0 || entry.IsExpired(now))
                        break;
                    entry.Visited = false;
                }
                steps--;
                entry = entry.Newer;
            }
            _hand = entry.Newer;
            if (++_takenThisLap >= _count)
            {
                _hand = null;
                _takenThisLap = 0;
            }
            return entry;
        }
    }

    private sealed class ScanState(WeakReference<CacheEngine<TKey, TValue>> cache)
    {
        public ITimer? Timer;

        public void Tick()
        {
            if (cache.TryGetTarget(out var target))
                target.RemoveExpired();
            else
                Timer?.Dispose();
        }
    }
}
