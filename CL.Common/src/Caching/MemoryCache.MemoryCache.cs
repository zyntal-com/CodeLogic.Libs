namespace CL.Common.Caching;

/// <summary>
/// A string-keyed <see cref="MemoryCache{TKey}"/> (ordinal keys) that adds <see cref="RemoveByPrefix"/> and
/// allocation-free <see cref="TryGet{T}(ReadOnlySpan{char}, out T)"/> lookups.
/// </summary>
public sealed class MemoryCache : MemoryCache<string>, ICache
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, CacheEngine<string, object?>.Entry>.AlternateLookup<ReadOnlySpan<char>> _spanLookup;

    /// <summary>Creates a cache.</summary>
    /// <param name="options">Limits and sweep interval; null uses the defaults.</param>
    /// <param name="timeProvider">Clock and timer source; null uses <see cref="TimeProvider.System"/>.</param>
    public MemoryCache(MemoryCacheOptions? options = null, TimeProvider? timeProvider = null)
        : base(options, timeProvider, StringComparer.Ordinal) =>
        _spanLookup = Engine.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <inheritdoc/>
    public bool TryGet<T>(ReadOnlySpan<char> key, out T? value) => Found(Engine.TryRead(_spanLookup, key, out var stored), stored, out value);

    /// <inheritdoc/>
    public int RemoveByPrefix(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        return Engine.RemoveWhere(key => key.StartsWith(prefix, StringComparison.Ordinal));
    }
}
