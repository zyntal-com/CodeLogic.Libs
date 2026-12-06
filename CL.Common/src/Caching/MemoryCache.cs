using CL.Common.Threading;

namespace CL.Common.Caching;

/// <summary>
/// A thread-safe in-process <see cref="ICache{TKey}"/>.
/// <list type="bullet">
/// <item>Expiration: absolute and/or sliding; expired entries are removed when read and by a periodic sweep.</item>
/// <item>Capacity: <see cref="MemoryCacheOptions.SizeLimit"/> and <see cref="MemoryCacheOptions.MaxEntries"/>; when
/// exceeded, entries are evicted lowest <see cref="CachePriority"/> first and, within a priority, oldest first among
/// those not read recently, down to <see cref="MemoryCacheOptions.CompactionPercentage"/> below the limit.</item>
/// <item>Tags: kept in a reverse index, so <see cref="RemoveByTag"/> touches only the tagged entries.</item>
/// <item>Stampede protection: <see cref="GetOrCreateAsync{T}"/> runs one factory per key at a time.</item>
/// </list>
/// Lookups take no lock and scale across threads; changes are serialized. Keys are never boxed (value-type keys such as <see cref="UInt128"/> hashes are stored as is). Time comes from the
/// <see cref="TimeProvider"/>, so expiration is testable with a fake clock.
/// </summary>
/// <typeparam name="TKey">The key type.</typeparam>
public class MemoryCache<TKey> : ICache<TKey>, IDisposable where TKey : notnull
{
    private readonly AsyncKeyedLock<TKey> _locks;

    /// <summary>Creates a cache.</summary>
    /// <param name="options">Limits and sweep interval; null uses the defaults (unbounded, 1-minute sweep).</param>
    /// <param name="timeProvider">Clock and timer source; null uses <see cref="TimeProvider.System"/>.</param>
    public MemoryCache(MemoryCacheOptions? options = null, TimeProvider? timeProvider = null)
        : this(options, timeProvider, null)
    {
    }

    /// <summary>Creates a cache with a custom key comparer.</summary>
    /// <param name="options">Limits and sweep interval; null uses the defaults.</param>
    /// <param name="timeProvider">Clock and timer source; null uses <see cref="TimeProvider.System"/>.</param>
    /// <param name="comparer">Key comparer; null uses the default equality comparer.</param>
    public MemoryCache(MemoryCacheOptions? options, TimeProvider? timeProvider, IEqualityComparer<TKey>? comparer)
    {
        Engine = new CacheEngine<TKey, object?>(options, timeProvider, comparer);
        _locks = new AsyncKeyedLock<TKey>(comparer);
    }

    /// <summary>The store.</summary>
    private protected CacheEngine<TKey, object?> Engine { get; }

    /// <inheritdoc/>
    public bool TryGet<T>(TKey key, out T? value) => Found(Engine.TryRead(key, out var stored), stored, out value);

    /// <inheritdoc/>
    public ValueTask<T> GetOrCreateAsync<T>(TKey key, Func<TKey, CancellationToken, ValueTask<T>> factory,
        CacheEntryOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (TryGet(key, out T? cached))
            return ValueTask.FromResult(cached!);
        return CreateAsync(key, factory, options, ct);
    }

    private async ValueTask<T> CreateAsync<T>(TKey key, Func<TKey, CancellationToken, ValueTask<T>> factory,
        CacheEntryOptions? options, CancellationToken ct)
    {
        using (await _locks.LockAsync(key, ct).ConfigureAwait(false))
        {
            // Another caller may have created it while we waited; that is not a second miss.
            if (Engine.TryRead(key, out var stored) && Is(stored, out T? created))
                return created!;
            var value = await factory(key, ct).ConfigureAwait(false);
            Set(key, value, options);
            return value;
        }
    }

    /// <inheritdoc/>
    public bool Set<T>(TKey key, T value, CacheEntryOptions? options = null) => Engine.Set(key, value, options);

    /// <inheritdoc/>
    public bool Remove(TKey key) => Engine.Remove(key);

    /// <inheritdoc/>
    public int RemoveByTag(string tag) => Engine.RemoveByTag(tag);

    /// <inheritdoc/>
    public void Clear() => Engine.Clear();

    /// <inheritdoc/>
    public CacheStatistics GetStatistics() => Engine.GetStatistics();

    /// <summary>Removes every expired entry now (the periodic sweep calls this).</summary>
    /// <returns>The number of entries removed.</returns>
    public int RemoveExpired() => Engine.RemoveExpired();

    /// <summary>Stops the background sweep. The cache stays usable; expired entries are then removed only when read.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the sweep timer.</summary>
    /// <param name="disposing">True when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
            Engine.Dispose();
    }

    /// <summary>Completes a lookup: a stored value of another type is a miss. Counts the outcome.</summary>
    private protected bool Found<T>(bool found, object? stored, out T? value)
    {
        if (found && Is(stored, out value))
        {
            Engine.CountHit();
            return true;
        }
        Engine.CountMiss();
        value = default;
        return false;
    }

    private static bool Is<T>(object? stored, out T? value)
    {
        if (stored is T typed)
        {
            value = typed;
            return true;
        }
        value = default;
        return stored is null && default(T) is null;
    }
}
