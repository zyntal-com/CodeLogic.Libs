# Caching

One result cache (`DataCache`) serves every connection that uses it:
- query results, opted into per query
- an entity cache for key lookups
- warm queries that refresh themselves in the background
- cross-node invalidation

Every write through CL.Data invalidates the results it affects, so cached reads are never stale after a write made through CL.Data.

## Turning it on

With `DataLibrary`, the cache comes from `config.data.cache.json`:

```json
{
  "enabled": true,
  "maxEntries": 10000, "maxMemoryMb": 256, "defaultTtlSeconds": 60,
  "entityCache": true, "entityCacheTtlSeconds": 300,
  "invalidationBus": "Database", "busConnection": "Main", "busPollIntervalMs": 500,
  "publishEvents": false
}
```

**Per connection:** `"cacheEnabled": false` opts a connection out of the shared cache. `"cacheEnabled": true` gives it a cache even when the cache is off for everyone else.

**Without the runtime:** `new DatabaseOptions { Cache = new DataCache(new DataCacheConfig { EntityCache = true }) }`. One `DataCache` can be shared by several databases.

## Cached queries

```csharp
var active = await db.Query<Product>().WithCache().Where(p => p.Active).ToListAsync();              // default TTL
var top = await db.Query<Product>().WithCache(TimeSpan.FromMinutes(5)).OrderByDescending(p => p.Sales).Take(10).ToListAsync();
var count = await db.Query<Order>().WithCache().CountAsync();

var report = await db.Query<Order>().WithCache()
    .Join<Customer>((o, c) => o.CustomerId == c.Id)             // projections, groups and joins inherit the policy
    .Select((o, c) => new { c.Name, o.Total })
    .ToListAsync();
```

**Entity cache:** with `entityCache` on, `GetByIdAsync` and `GetByKeyAsync` answer repeated lookups from memory.
- **Per-row eviction:** a write that names its rows drops only those rows' lookups. That covers updates, deletes,
  increments and adjustments by key, and inserts (they drop a cached "not found" for their keys). Updating one customer
  keeps every other customer's lookup cached.
- **Whole-table eviction:** a write whose rows are not known drops every lookup of the table: set-based updates and
  deletes, upserts, bulk copy, inserts of more than 64 rows, raw SQL, and an `Invalidate` call with the table tag.
- **Transactions:** every write of a transaction is judged on its own, and all of it takes effect at commit. An update by
  key next to a set-based update of the same table drops every lookup of that table.
- **Query results** (`WithCache()` queries) are dropped on any write to a table they read, as before.

**How results are stored:**
- **Fresh objects:** results are kept as raw rows and materialized on every hit, so callers get fresh objects and can't change what's cached.
- **Shared instances (opt-in):** `WithCache(new CachePolicy { ShareInstances = true })` lets hits return the same entity
  instances to every caller instead of building copies: the fastest hit (about 0.2 µs for a row by key). Use it only for
  data you read and never change: a property one caller sets is seen by every other caller until the entry is dropped,
  and it is not written to the database. A list result is a new list on every call; its elements are shared. Results
  with and without the setting are separate entries, so code that didn't ask for shared instances never gets one.
  `"entityCacheShareInstances": true` does the same for the entity cache (`GetByIdAsync`/`GetByKeyAsync`). The memory
  limit counts the cached rows, not the shared objects built from them.
- **One load:** concurrent misses for the same query run it once.
- **Measured on MySQL:** a cached key lookup takes about **1.7 µs** against 1.4 ms from the database, and a cached 100-row list about **18 µs**.

## `CachePolicy`

```csharp
var policy = new CachePolicy
{
    Ttl = TimeSpan.FromMinutes(10),
    Sliding = false,                       // true: the lifetime restarts on every hit
    Tags = ["catalog"],                    // extra tags you can invalidate yourself
    Refresh = TimeSpan.FromMinutes(1),     // warm query: re-read in the background every minute
    IdleRefreshes = 3,                     // stop refreshing after 3 periods without a hit
};
var categories = await db.Query<Category>().WithCache(policy).ToListAsync();

db.Options.Cache!.Invalidate(["catalog"]);   // drop everything tagged "catalog"
```

**One entry per policy:** the same query cached under different policies (TTL, sliding, refresh, tags, `InvalidateOnWrite`) gets separate entries, so a dashboard's stale-on-purpose result is never served to a caller that expects invalidation on write. Use one shared `CachePolicy` instance (or equal settings) where callers should share an entry.

**Warm queries:** a warm query never makes a caller wait for the database. `DataLibrary` runs the refresh loop. Without the runtime, call `cache.StartRefreshing(scheduler)`, or call `RefreshDueAsync()` from your own scheduler.

**Stale-while-refresh (`InvalidateOnWrite = false`):** for dashboards and leaderboards over tables that are written all
the time, a cold read after every write costs more than a few seconds of staleness. With `InvalidateOnWrite = false` a
write to the tables a result reads does not drop it: callers keep getting the current result, and the refresh loop reads
it again at its next tick (so the lag is about one tick, not one `Refresh` period). Without `Refresh` the result simply
lives until its `Ttl`. Invalidating one of the policy's own `Tags` still drops it.

```csharp
var board = new CachePolicy { Refresh = TimeSpan.FromSeconds(30), InvalidateOnWrite = false, Tags = ["leaderboard"] };
var top = await db.Query<Player>().OrderByDescending(p => p.Score).Take(50).WithCache(board).ToListAsync();

await db.Options.Cache!.RefreshAsync(["leaderboard"]);   // reload now, in place: readers never wait
```

`RefreshAsync(tags)` reloads warm and shielded results carrying the tags in place and drops the other results that carry
them. `WithCache` also works after `Select` (`q.Select(...).WithCache(policy)`).

## Invalidation

- **Automatic tags:** every cached result is tagged with each table it reads, including joined and sub-queried tables.
- **Entity writes, upserts, set-based updates and deletes, and bulk copy** drop the tags of the tables they touch.
- **Raw `ExecuteSqlAsync`** drops everything cached for that connection; `ExecuteSqlAsync(sql, tables)` drops only the results reading those tables. So does a raw query that runs as a write (`SqlIntent.Write`, or a statement `Auto` does not see as a plain read).
- **Keys:** a cached result is keyed by the connection, the SQL and every parameter value; array and list parameters are keyed element by element.
- **Transactions:** reads inside a transaction never use the cache. Invalidations wait for commit, and a rollback drops nothing.
- **Races:** a write that happens while a query is loading keeps that (possibly stale) result out of the cache.

**Writes CL.Data doesn't see** (other applications, manual SQL, triggers) aren't invalidated. Use a TTL that fits, or invalidate tags yourself.

## Several application nodes

Tags include the connection name, so every node must use the same connection names. `invalidationBus` picks how
invalidations travel:

| Bus | How | Use when |
|---|---|---|
| `None` | stays in this process | a single node |
| `Events` | `CacheInvalidatedEvent` on the CodeLogic event bus (`EventBusCacheBus`) | in-process, or the host bridges the event bus between nodes |
| `Database` | rows in a small `cl_data_cache_bus` table that every node polls (`DatabaseCacheBus`) | several nodes, with no extra infrastructure |

**Delivery:**
- A publication failure leaves the database result intact. Monitor `cl.data.recovery.failures` for publish, subscriber and invalidation failures. Each in-process recipient gets a delivery attempt even if another throws. Remote nodes can retain stale entries until expiry when publication fails.
- `DatabaseCacheBus` polls periodically and prunes old rows. A failed receiver returns a poll error and the next poll retries the row. The ten-second overlap covers short commit reordering. A transaction delayed longer can be missed. Use bounded TTLs and uncached primary reads for reconciliation. Multiline entity keys retain their exact tags. During a rolling upgrade, older subscribers invalidate the affected connection for those messages.
- In code, `cache.UseBus(new InProcessCacheBus("channel"))` links caches inside one process.

## Statistics

```csharp
var cache = db.Options.Cache!;
Console.WriteLine($"{cache.Hits} hits, {cache.Misses} misses, {cache.WarmQueries} warm, {cache.Statistics.Count} entries");
```

**Events and metrics:**
- With `publishEvents`, every cached read publishes `CacheHitEvent` or `CacheMissEvent`.
- The meters `cl.data.cache.hits` and `cl.data.cache.misses` always count (see [Telemetry](telemetry.md)). They are observable counters: read from the caches when a listener collects, so a hit costs nothing extra.
- `cl.data.cache.entries` and `cl.data.cache.size` (bytes) show what the caches hold now; `cl.data.cache.evictions` and `cl.data.cache.refreshes` count what the limits pushed out and what was reloaded in the background.

**Limits.** `maxEntries` and `maxMemoryMb` bound the cache as a whole. `maxEntryKb` (0 = off) keeps a single huge
result out, so it can't push everything else out. `maxWarmQueries` (default 1,000) bounds the queries kept warm; past
it a further warm query is cached as an ordinary one.

**Keys.** The fast digests are seeded per process, so a key cannot be predicted or made to collide from outside. A
parameter of a type CL.Data cannot describe (it inherits `ToString`) is never served from the cache.

### Selecting a cache digest

Use `WithCache(new CachePolicy { HashAlgorithm = CacheHashAlgorithm.Sha256 })` to select the final
digest for one query. XXH128 is the default. XXH3-64 verifies matching keys against their encoded
bytes. SHA-256 retains its full digest. Experimental MeowHash128 uses the default seed of MeowHash
0.5/calico and requires x64 AES-NI and SSSE3. Check `CacheHashAlgorithms.IsSupported(algorithm)`
before selecting it. An unavailable algorithm returns `data.cache_hash_unsupported`.

For a frequently repeated compiled query, set `KeyStrategy = CacheKeyStrategy.CompiledArguments`
on its policy. Each eligible plan keeps a process-local identity. A hit combines that identity
with the evaluated scalar arguments and skips creating SQL parameter objects. Collection arguments
and policies with custom tags use the command key. The cache still observes transaction bypass,
write invalidation, read routing, expiry and the selected instance-sharing behavior.
