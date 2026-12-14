using System.Collections.Concurrent;
using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;
using SqlKit = CL.Data.Sql.Sql;

namespace CL.Data.Caching;

/// <summary>
/// Carries cache invalidations between nodes, so a write on one server drops the stale results cached on the others.
/// Tags include the connection name, so every node must use the same connection names.
/// </summary>
public interface ICacheInvalidationBus : IAsyncDisposable
{
    /// <summary>Sends <paramref name="tags"/> to the other nodes.</summary>
    ValueTask PublishAsync(IReadOnlyList<string> tags, CancellationToken ct = default);

    /// <summary>Calls <paramref name="onRemote"/> with invalidations published by other nodes.</summary>
    void Subscribe(Action<IReadOnlyList<string>> onRemote);
}

/// <summary>Links caches in one process (several databases or hosts sharing a channel name).</summary>
/// <param name="channel">Channel name; buses with the same name hear each other.</param>
public sealed class InProcessCacheBus(string channel = "default") : ICacheInvalidationBus
{
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<InProcessCacheBus, byte>> Channels = new();
    private Action<IReadOnlyList<string>>? _handler;

    /// <inheritdoc />
    public ValueTask PublishAsync(IReadOnlyList<string> tags, CancellationToken ct = default)
    {
        if (!Channels.TryGetValue(channel, out var members)) return ValueTask.CompletedTask;
        Exception? failure = null;
        foreach (var member in members.Keys)
        {
            if (ReferenceEquals(member, this)) continue;
            try { member._handler?.Invoke(tags); }
            catch (Exception ex) { failure ??= ex; }
        }
        return failure is null ? ValueTask.CompletedTask : ValueTask.FromException(failure);
    }

    /// <inheritdoc />
    public void Subscribe(Action<IReadOnlyList<string>> onRemote)
    {
        _handler = onRemote;
        Channels.GetOrAdd(channel, _ => new()).TryAdd(this, 0);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (Channels.TryGetValue(channel, out var members)) members.TryRemove(this, out _);
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Cross-node invalidation through a table (<c>cl_data_cache_bus</c>) in a shared database: no extra infrastructure. Each
/// published invalidation is a row; every node polls for rows written by the others (<see cref="PollAsync"/>, run by
/// <see cref="Start"/>), and old rows are pruned. Use a database without its own cache for the bus.
/// </summary>
public sealed class DatabaseCacheBus : ICacheInvalidationBus
{
    /// <summary>Name of the bus table.</summary>
    public const string Table = "cl_data_cache_bus";

    private const int MaxTagsLength = 4000;
    private const string EncodedSuffix = ":v2";
    private static string ConnectionWildcard(string tag) => tag[..(tag.IndexOf('|') + 1)] + "*";
    private readonly Database _db;
    private readonly TimeSpan _retention;
    private Action<IReadOnlyList<string>>? _handler;
    // Ids are handed out when a row is inserted, not when it commits, so a row can become visible after a row with a higher
    // id was already read. Every poll therefore reads again from _floor, the highest id first seen at least Overlap ago,
    // and skips the rows it has applied (_seen: id and when it was first seen).
    private readonly Dictionary<long, long> _seen = [];
    private long _floor;
    private int _polls;
    private bool _ensured;
    private bool _pollFailing;
    private IDisposable? _job;

    /// <summary>A bus over <paramref name="db"/>; rows older than <paramref name="retention"/> (default 10 minutes) are pruned.</summary>
    public DatabaseCacheBus(Database db, TimeSpan? retention = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        _db = db;
        _retention = retention ?? TimeSpan.FromMinutes(10);
    }

    /// <summary>This node's identity in the bus table.</summary>
    public string Node { get; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// How long after a row was first seen rows with lower ids are still picked up (an insert that commits later than that
    /// is missed; cached results then live until their TTL).
    /// </summary>
    internal TimeSpan Overlap { get; set; } = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public void Subscribe(Action<IReadOnlyList<string>> onRemote) => _handler = onRemote;

    /// <inheritdoc />
    public async ValueTask PublishAsync(IReadOnlyList<string> tags, CancellationToken ct = default)
    {
        if (tags.Count == 0) return;
        if ((await EnsureAsync(ct).ConfigureAwait(false)).IsFailure)
        {
            Telemetry.DataTelemetry.RecoveryFailed("cache.publish");
            return;
        }
        var node = Node;
        string text;
        if (tags.Any(tag => tag.Contains('\n')))
        {
            // The first line holds exact tags. Older subscribers split on newlines and invalidate
            // the affected connections using the wildcard lines that follow it.
            var fallback = string.Join('\n', tags.Select(ConnectionWildcard).Distinct(StringComparer.Ordinal));
            var encoded = string.Join(',', tags.Select(tag => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(tag))));
            text = encoded + "\n" + fallback;
            if (text.Length <= MaxTagsLength) node += EncodedSuffix;
            else text = fallback;
        }
        else
        {
            text = string.Join('\n', tags);
            if (text.Length > MaxTagsLength) text = ConnectionWildcard(tags[0]);
        }
        var published = await _db.ExecuteSqlAsync(
            $"INSERT INTO {CL.Data.Schema.SystemTables.Name(_db, Table)} ({SqlKit.Identifier("node")}, {SqlKit.Identifier("tags")}, {SqlKit.Identifier("created_at")}) VALUES ({node}, {text}, {_db.Options.Time.GetUtcNow()})",
            ct, invalidate: false).ConfigureAwait(false);
        if (published.IsFailure) Telemetry.DataTelemetry.RecoveryFailed("cache.publish");
    }

    /// <summary>Reads invalidations published by other nodes since the last poll and applies them. Returns how many rows were applied.</summary>
    public async ValueTask<Result<int>> PollAsync(CancellationToken ct = default)
    {
        var ensured = await EnsureAsync(ct).ConfigureAwait(false);
        if (ensured.IsFailure) return ensured.Error!;
        // Replay retained messages on the first poll. The subscriber can already have cached data by then.
        var rows = await _db.SqlReadAsync(
            $"SELECT {SqlKit.Identifier("id")}, {SqlKit.Identifier("node")}, {SqlKit.Identifier("tags")} FROM {CL.Data.Schema.SystemTables.Name(_db, Table)} WHERE {SqlKit.Identifier("id")} > {_floor} ORDER BY {SqlKit.Identifier("id")}",
            static r => (Id: Convert.ToInt64(r.GetValue(0), System.Globalization.CultureInfo.InvariantCulture), Node: r.GetString(1), Tags: r.GetString(2)), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (rows.IsFailure) return rows.Error!;

        var applied = 0;
        var now = _db.Options.Time.GetUtcNow().UtcTicks;
        foreach (var row in rows.Value!)
        {
            if (!_seen.TryAdd(row.Id, now)) continue;   // read again inside the overlap: already applied
            var encoded = row.Node.EndsWith(EncodedSuffix, StringComparison.Ordinal);
            var sender = encoded ? row.Node.AsSpan(0, row.Node.Length - EncodedSuffix.Length) : row.Node.AsSpan();
            if (sender.SequenceEqual(Node)) continue;
            try
            {
                _handler?.Invoke(encoded
                    ? row.Tags[..row.Tags.IndexOf('\n')].Split(',').Select(tag => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(tag))).ToArray()
                    : row.Tags.Split('\n'));
            }
            catch (Exception ex)
            {
                _seen.Remove(row.Id);
                Telemetry.DataTelemetry.RecoveryFailed("cache.receive");
                return Errors.DataErrors.ProviderError("Cache invalidation delivery failed.", ex.GetType().Name);
            }
            applied++;
        }

        // Stop reading again below the highest id that has been known for the whole overlap.
        var floor = _floor;
        foreach (var (id, seenAt) in _seen)
            if (id > floor && now - seenAt >= Overlap.Ticks) floor = id;
        if (floor != _floor)
        {
            _floor = floor;
            foreach (var id in _seen.Keys)
                if (id <= floor) _seen.Remove(id);
        }

        if (++_polls % 100 == 0)
            await _db.ExecuteSqlAsync($"DELETE FROM {CL.Data.Schema.SystemTables.Name(_db, Table)} WHERE {SqlKit.Identifier("created_at")} < {_db.Options.Time.GetUtcNow() - _retention}",
                ct, invalidate: false).ConfigureAwait(false);
        return applied;
    }

    /// <summary>Polls on <paramref name="scheduler"/> every <paramref name="interval"/> (default 500 ms).</summary>
    public void Start(DataScheduler scheduler, TimeSpan? interval = null)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        _job?.Dispose();
        _job = scheduler.Every("cache-bus-" + Node, interval ?? TimeSpan.FromMilliseconds(500), async ct =>
        {
            var polled = await PollAsync(ct).ConfigureAwait(false);
            if (polled.IsSuccess)
            {
                _pollFailing = false;
                return;
            }
            // A failed poll surfaces through the scheduler's job results (the host logs them): once per outage, not on
            // every poll.
            if (_pollFailing || ct.IsCancellationRequested) return;
            _pollFailing = true;
            throw new InvalidOperationException($"Cache bus poll on '{_db.Name}' failed: {polled.Error!.Message}");
        });
    }

    private async ValueTask<Result<bool>> EnsureAsync(CancellationToken ct)
    {
        if (_ensured) return false;
        var table = SystemTables.Table(_db, Table,
        [
            SystemTables.Column(_db, "id", typeof(long), DataType.BigInt) with { Identity = true },
            SystemTables.Column(_db, "node", typeof(string), DataType.String, 64),
            SystemTables.Column(_db, "tags", typeof(string), DataType.String, MaxTagsLength),
            SystemTables.Column(_db, "created_at", typeof(DateTimeOffset), DataType.DateTimeOffset),
        ], ["id"]);
        var ensured = await SystemTables.EnsureAsync(_db, table, ct).ConfigureAwait(false);
        if (ensured.IsSuccess) _ensured = true;
        return ensured;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _job?.Dispose();
        return ValueTask.CompletedTask;
    }
}
