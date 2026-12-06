// CPU-only scenarios on SQLite (no network): result-cache hits, multi-row reads against Dapper, and how cache hits scale
// across threads. They use only public API, so the same code measures before and after a change.
//
//   dotnet run -c Release --project benchmarks/Data.Benchmarks -- --filter *SqliteRead* *SqliteCache* *CacheScaling*
//   dotnet run -c Release --project benchmarks/Data.Benchmarks -- --quick Cached      (bytes and rough time per hit)
//   dotnet run -c Release --project benchmarks/Data.Benchmarks -- --scaling           (million hits per second at 1, 4 and 16 threads)
using System.Collections.Concurrent;
using System.Diagnostics;
using BenchmarkDotNet.Attributes;
using CL.Common.Caching;
using CL.Data;
using CL.Data.Caching;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Query;
using CodeLogic.Core.Results;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Data.Benchmarks;

/// <summary><c>bench_items</c> read with the types SQLite returns (INTEGER is a 64-bit integer): no conversion per value.</summary>
[Table(Name = "bench_items")]
public sealed partial class BenchRowWide
{
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public long Stock { get; set; }
}

/// <summary><c>bench_items</c> read into 32-bit properties: every integer SQLite returns has to be narrowed.</summary>
[Table(Name = "bench_items")]
public sealed partial class BenchRowNarrow
{
    [Column(Primary = true, AutoIncrement = true)] public int Id { get; set; }
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public int Stock { get; set; }
}

/// <summary>A projection target (not an entity).</summary>
[DataRow]
public sealed partial class BenchDto
{
    public long Id { get; set; }
    public string Label { get; set; } = "";
    public long Total { get; set; }
}

internal static class SqliteBench
{
    public static (Database Db, string Path, string ConnectionString) Open(string name, DatabaseOptions? options = null)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cl-data-bench-{Guid.NewGuid():N}.db");
        var db = Database.Create(name, CL.Data.Sqlite.SqliteDataProvider.Instance,
            new DataConnectionConfig { Provider = "sqlite", Database = path }, options ?? new DatabaseOptions()).ValueOrThrow();
        return (db, path, db.Primary.DataSource.ConnectionString);
    }

    public static async Task CloseAsync(Database db, string path)
    {
        await db.DisposeAsync();
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
            if (File.Exists(file)) File.Delete(file);
    }
}

/// <summary>
/// One hundred rows per call on a local SQLite file, CL.Data against Dapper: entities whose property types match what the
/// driver returns, entities that need a conversion per value, a <c>Select</c> projection and raw SQL into a row type.
/// </summary>
[CategoriesColumn]
public class SqliteReadBenchmarks
{
    private const string ListSql =
        "SELECT \"Id\", \"Sku\", \"Name\", \"Stock\" FROM \"bench_items\" WHERE \"Stock\" > @min ORDER BY \"Id\" LIMIT 100";
    private const string DtoSql =
        "SELECT \"Id\", \"Name\" AS \"Label\", \"Stock\" AS \"Total\" FROM \"bench_items\" WHERE \"Stock\" > @min ORDER BY \"Id\" LIMIT 100";

    private static readonly CompiledQuery<BenchRowWide, long> WideAbove =
        CompiledQuery.For<BenchRowWide, long>((q, min) => q.Where(i => i.Stock > min).OrderBy(i => i.Id).Take(100));

    private string _path = null!;
    private string _cs = null!;
    private Database _db = null!;
    private long _min = 10;

    [GlobalSetup]
    public async Task Setup()
    {
        (_db, _path, _cs) = SqliteBench.Open("bench-sqlite-read");
        await BenchSeed.SeedAsync(_db);
    }

    [GlobalCleanup]
    public Task Cleanup() => SqliteBench.CloseAsync(_db, _path);

    [Benchmark(Baseline = true), BenchmarkCategory("SqliteList100")]
    public async Task<int> Dapper_List100()
    {
        await using var c = new SqliteConnection(_cs);
        return (await c.QueryAsync<BenchRowWide>(ListSql, new { min = _min })).AsList().Count;
    }

    [Benchmark, BenchmarkCategory("SqliteList100")]
    public async Task<int> CLData_List100() =>
        (await _db.Query<BenchRowWide>().Where(i => i.Stock > _min).OrderBy(i => i.Id).Take(100).ToListAsync()).Value!.Count;

    [Benchmark, BenchmarkCategory("SqliteList100")]
    public async Task<int> CLData_Compiled_List100() => (await WideAbove.ToListAsync(_db, _min)).Value!.Count;

    [Benchmark(Baseline = true), BenchmarkCategory("SqliteList100Narrow")]
    public async Task<int> Dapper_List100_Narrow()
    {
        await using var c = new SqliteConnection(_cs);
        return (await c.QueryAsync<BenchRowNarrow>(ListSql, new { min = _min })).AsList().Count;
    }

    [Benchmark, BenchmarkCategory("SqliteList100Narrow")]
    public async Task<int> CLData_List100_Narrow()
    {
        var min = (int)_min;
        return (await _db.Query<BenchRowNarrow>().Where(i => i.Stock > min).OrderBy(i => i.Id).Take(100).ToListAsync()).Value!.Count;
    }

    [Benchmark(Baseline = true), BenchmarkCategory("SqliteProjection100")]
    public async Task<int> Dapper_Projection100()
    {
        await using var c = new SqliteConnection(_cs);
        return (await c.QueryAsync<BenchDto>(DtoSql, new { min = _min })).AsList().Count;
    }

    [Benchmark, BenchmarkCategory("SqliteProjection100")]
    public async Task<int> CLData_Projection100() =>
        (await _db.Query<BenchRowWide>().Where(i => i.Stock > _min).OrderBy(i => i.Id).Take(100)
            .Select(i => new BenchDto { Id = i.Id, Label = i.Name, Total = i.Stock }).ToListAsync()).Value!.Count;

    [Benchmark, BenchmarkCategory("SqliteProjection100")]
    public async Task<int> CLData_RawDto100() =>
        (await _db.SqlQueryAsync<BenchDto>(
            $"SELECT \"Id\", \"Name\" AS \"Label\", \"Stock\" AS \"Total\" FROM \"bench_items\" WHERE \"Stock\" > {_min} ORDER BY \"Id\" LIMIT 100")).Value!.Count;
}

/// <summary>
/// Result-cache hits (nothing reaches the database): an ordinary query, a compiled query and a key lookup on the entity
/// cache. A dictionary lookup that hands out one shared object is the floor.
/// </summary>
[CategoriesColumn]
public class SqliteCacheBenchmarks
{
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(1);
    private static readonly CompiledQuery<BenchItem, long> CachedById =
        CompiledQuery.For<BenchItem, long>((q, id) => q.Where(i => i.Id == id).WithCache(TimeSpan.FromHours(1)));

    private readonly ConcurrentDictionary<long, BenchItem> _floor = new();
    private string _path = null!;
    private Database _db = null!;
    private DataCache _cache = null!;
    private long _id;

    [GlobalSetup]
    public async Task Setup()
    {
        _cache = new DataCache(new DataCacheConfig { EntityCache = true, EntityCacheTtlSeconds = 3600 });
        (_db, _path, _) = SqliteBench.Open("bench-sqlite-cache", new DatabaseOptions { Cache = _cache });
        var ids = await BenchSeed.SeedAsync(_db);
        _id = ids[500];
        _floor[_id] = (await CLData_Cached_Linq_GetById())!;
        await CLData_Cached_Compiled_GetById();
        await CLData_Cached_Repo_GetById();
        await CLData_Cached_Compiled_GetById_Shared();
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        await SqliteBench.CloseAsync(_db, _path);
        _cache.Dispose();
    }

    [Benchmark(Baseline = true), BenchmarkCategory("SqliteCachedHit")]
    public Task<BenchItem?> Dictionary_Hit() => Task.FromResult(_floor.TryGetValue(_id, out var item) ? item : null);

    [Benchmark, BenchmarkCategory("SqliteCachedHit")]
    public async Task<BenchItem?> CLData_Cached_Linq_GetById() =>
        (await _db.Query<BenchItem>().Where(i => i.Id == _id).WithCache(Ttl).FirstOrDefaultAsync()).Value;

    [Benchmark, BenchmarkCategory("SqliteCachedHit")]
    public async Task<BenchItem?> CLData_Cached_Compiled_GetById() => (await CachedById.FirstOrDefaultAsync(_db, _id)).Value;

    /// <summary>The same hit with <see cref="CachePolicy.ShareInstances"/>: every caller gets the one cached instance.</summary>
    [Benchmark, BenchmarkCategory("SqliteCachedHit")]
    public async Task<BenchItem?> CLData_Cached_Compiled_GetById_Shared() => (await SharedById.FirstOrDefaultAsync(_db, _id)).Value;

    private static readonly CompiledQuery<BenchItem, long> SharedById =
        CompiledQuery.For<BenchItem, long>((q, id) => q.Where(i => i.Id == id).WithCache(new CachePolicy { Ttl = TimeSpan.FromHours(1), ShareInstances = true }));

    [Benchmark, BenchmarkCategory("SqliteCachedHit")]
    public async Task<BenchItem?> CLData_Cached_Repo_GetById() => (await _db.Repository<BenchItem>().GetByIdAsync(_id)).Value;
}

/// <summary>
/// The same cache hit from 1, 4 and 16 dedicated threads, on the result cache (a compiled query) and on the store under
/// it. The time is per hit (OperationsPerInvoke), so a path that scales shows about 1/4 and 1/16 of the one-thread time.
/// </summary>
[CategoriesColumn]
public class CacheScalingBenchmarks
{
    private const int PerThread = 100_000;
    private const int HotKeys = 64;

    private static readonly CompiledQuery<BenchItem, long> CachedById =
        CompiledQuery.For<BenchItem, long>((q, id) => q.Where(i => i.Id == id).WithCache(TimeSpan.FromHours(1)));

    private string _path = null!;
    private Database _db = null!;
    private DataCache _cache = null!;
    private MemoryCache<UInt128> _store = null!;
    private long[] _ids = [];

    [GlobalSetup]
    public async Task Setup()
    {
        _cache = new DataCache();
        (_db, _path, _) = SqliteBench.Open("bench-sqlite-scaling", new DatabaseOptions { Cache = _cache });
        _ids = [.. (await BenchSeed.SeedAsync(_db)).Take(HotKeys)];
        foreach (var id in _ids) (await CachedById.FirstOrDefaultAsync(_db, id)).ValueOrThrow();

        _store = new MemoryCache<UInt128>(new MemoryCacheOptions { MaxEntries = 10_000, SizeLimit = 256L * 1024 * 1024 });
        for (var i = 0; i < HotKeys; i++)
            _store.Set((UInt128)i, (object)_ids, new CacheEntryOptions { AbsoluteExpiration = TimeSpan.FromHours(1), Size = 100, Tags = ["bench|table:t"] });
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        await SqliteBench.CloseAsync(_db, _path);
        _cache.Dispose();
        _store.Dispose();
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = PerThread), BenchmarkCategory("CacheScaling")]
    public void Cached_Hit_T1() => Run(1, CachedHits);

    [Benchmark(OperationsPerInvoke = 4 * PerThread), BenchmarkCategory("CacheScaling")]
    public void Cached_Hit_T4() => Run(4, CachedHits);

    [Benchmark(OperationsPerInvoke = 16 * PerThread), BenchmarkCategory("CacheScaling")]
    public void Cached_Hit_T16() => Run(16, CachedHits);

    [Benchmark(Baseline = true, OperationsPerInvoke = PerThread), BenchmarkCategory("StoreScaling")]
    public void Store_Hit_T1() => Run(1, StoreHits);

    [Benchmark(OperationsPerInvoke = 4 * PerThread), BenchmarkCategory("StoreScaling")]
    public void Store_Hit_T4() => Run(4, StoreHits);

    [Benchmark(OperationsPerInvoke = 16 * PerThread), BenchmarkCategory("StoreScaling")]
    public void Store_Hit_T16() => Run(16, StoreHits);

    private void CachedHits(int thread)
    {
        for (var i = 0; i < PerThread; i++)
        {
            // A hit completes synchronously; anything else (an expired entry being reloaded) is waited for.
            var pending = CachedById.FirstOrDefaultAsync(_db, _ids[(thread * 7 + i) % HotKeys]);
            var result = pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();
            if (result.Value is null) throw new InvalidOperationException("The cached row is missing.");
        }
    }

    private void StoreHits(int thread)
    {
        for (var i = 0; i < PerThread; i++)
            if (!_store.TryGet<object>((UInt128)((thread * 7 + i) % HotKeys), out _)) throw new InvalidOperationException("The stored entry is missing.");
    }

    private static void Run(int threads, Action<int> body)
    {
        using var start = new Barrier(threads + 1);
        var workers = new Thread[threads];
        for (var t = 0; t < threads; t++)
        {
            var thread = t;
            workers[t] = new Thread(() =>
            {
                start.SignalAndWait();
                body(thread);
            }) { IsBackground = true };
            workers[t].Start();
        }
        start.SignalAndWait();
        foreach (var worker in workers) worker.Join();
    }

    /// <summary><c>--scaling</c>: million hits per second at 1, 4 and 16 threads, in seconds instead of a full benchmark run.</summary>
    public static async Task<int> ProfileAsync()
    {
        var suite = new CacheScalingBenchmarks();
        await suite.Setup();
        try
        {
            Console.WriteLine($"{"Hits per second (millions)",-28} {"1 thread",10} {"4 threads",10} {"16 threads",11} {"16 vs 1",8}");
            foreach (var (name, body) in new (string, Action<int>)[] { ("Result cache, compiled query", suite.CachedHits), ("Store TryGet", suite.StoreHits) })
            {
                var rates = new double[3];
                var counts = new[] { 1, 4, 16 };
                for (var c = 0; c < counts.Length; c++)
                {
                    Run(counts[c], body);   // warm up at this width
                    var best = 0.0;
                    for (var round = 0; round < 5; round++)
                    {
                        var timer = Stopwatch.StartNew();
                        Run(counts[c], body);
                        best = Math.Max(best, counts[c] * (double)PerThread / timer.Elapsed.TotalSeconds / 1e6);
                    }
                    rates[c] = best;
                }
                Console.WriteLine($"{name,-28} {rates[0],10:N2} {rates[1],10:N2} {rates[2],11:N2} {rates[2] / rates[0],7:N1}x");
            }
            return 0;
        }
        finally
        {
            await suite.Cleanup();
        }
    }
}
