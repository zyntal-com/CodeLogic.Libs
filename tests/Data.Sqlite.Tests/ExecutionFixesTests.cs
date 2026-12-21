using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using CL.Data.Caching;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Hosting;
using CL.Data.Providers;
using CL.Data.Routing;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Events;
using CodeLogic.Core.Results;
using CodeLogic.Framework.Libraries;
using Data.Conformance;

namespace Data.Sqlite.Tests;

[Collection("sqlite")]
public sealed class SqliteExecutionFixesTests(SqliteFixture fixture) : ExecutionFixesConformance(fixture)
{
    [Fact]
    public async Task A_trigger_ending_the_transaction_during_save_reports_both_errors()
    {
        await using var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
        (await tx.Db.ExecuteSqlAsync(SqlText.Raw(
            "CREATE TRIGGER stop_save BEFORE INSERT ON conf_products WHEN NEW.Sku = 'stop' " +
            "BEGIN SELECT RAISE(ROLLBACK, 'stop'); END"))).ValueOrThrow();
        var unit = tx.Db.CreateUnitOfWork();
        var first = unit.Add(new Product { Sku = "first" }).ValueOrThrow();
        unit.Add(new ProductTag { ProductId = 1, Tag = "between" }).ValueOrThrow();   // or both products would go out in one statement
        unit.Add(new Product { Sku = "stop" }).ValueOrThrow();
        var failure = (await unit.SaveChangesAsync()).Error!;
        Assert.Equal("data.rollback_failed", failure.Code);
        Assert.NotNull(failure.InnerError);
        Assert.NotNull(failure.InnerError.InnerError);
        Assert.True(first.Id > 0);
        Assert.True((await tx.CommitAsync()).IsFailure);
        Assert.True((await unit.SaveChangesAsync()).IsFailure);
    }
}

/// <summary>The read-your-writes window starts when a write becomes visible, also when it did not pass the pipeline as a write.</summary>
public sealed class StickyAfterWriteTests : IAsyncLifetime
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"cl-data-sticky-{Guid.NewGuid():N}.db");
    private readonly ManualClock _clock = new();
    private Database _db = null!;

    public async Task InitializeAsync()
    {
        _db = Database.Create("sticky", new FaultyProvider(), new DataConnectionConfig
        {
            Provider = "faulty",
            Host = "localhost",
            Database = _file,
            ReadPreference = ReadPreference.PreferReplica,
            StickyAfterWriteMs = 1000,
            RetryCount = 0,
            Replicas = [new ReplicaConfig { Name = "r1", Host = "r1" }],
        }, new DatabaseOptions { Time = _clock }).ValueOrThrow();
        foreach (var node in new[] { _db.Primary }.Concat(_db.Replicas))
        {
            await using var connection = await node.DataSource.OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE TABLE who (node TEXT NOT NULL); INSERT INTO who VALUES ('{node.Name}');";
            await command.ExecuteNonQueryAsync();
        }
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _file, _file + ".r1" })
            try { File.Delete(file); } catch (IOException) { }
    }

    private async Task<string> Who() => (await _db.SqlScalarAsync<string>($"SELECT node FROM who")).ValueOrThrow()!;

    [Fact]
    public async Task The_window_starts_when_a_transaction_that_wrote_commits()
    {
        Assert.Equal("r1", await Who());
        await using (var tx = (await _db.BeginTransactionAsync()).ValueOrThrow())
        {
            (await tx.Db.ExecuteSqlAsync($"UPDATE who SET node = node")).ValueOrThrow();   // t = 0
            _clock.Now = _clock.Now.AddMilliseconds(1200);
            (await tx.CommitAsync()).ThrowIfFailure();                                      // t = 1.2 s
        }
        _clock.Now = _clock.Now.AddMilliseconds(50);
        Assert.Equal("primary", await Who());                                // 50 ms after the commit
        _clock.Now = _clock.Now.AddMilliseconds(1000);
        Assert.Equal("r1", await Who());
    }

    [Fact]
    public async Task A_transaction_that_only_read_or_rolled_back_starts_no_window()
    {
        await using (var tx = (await _db.BeginTransactionAsync()).ValueOrThrow())
        {
            (await tx.Db.SqlScalarAsync<string>($"SELECT node FROM who")).ValueOrThrow();
            (await tx.CommitAsync()).ThrowIfFailure();
        }
        Assert.Equal("r1", await Who());

        await using (var tx = (await _db.BeginTransactionAsync()).ValueOrThrow())
        {
            (await tx.Db.ExecuteSqlAsync($"UPDATE who SET node = node")).ValueOrThrow();
            _clock.Now = _clock.Now.AddMilliseconds(1200);                   // past the window of the statement itself
            (await tx.RollbackAsync()).ThrowIfFailure();
        }
        Assert.Equal("r1", await Who());
    }

    [Fact]
    public async Task The_window_starts_after_caller_code_ran_on_a_primary_connection()
    {
        (await _db.WithConnectionAsync(async (connection, _, ct) =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE who SET node = node";
            return await command.ExecuteNonQueryAsync(ct);
        })).ValueOrThrow();
        Assert.Equal("primary", await Who());
        _clock.Now = _clock.Now.AddMilliseconds(1100);
        Assert.Equal("r1", await Who());

        // Inside a transaction the caller's writes become visible at the commit.
        await using (var tx = (await _db.BeginTransactionAsync()).ValueOrThrow())
        {
            (await tx.Db.WithConnectionAsync(static (_, _, _) => ValueTask.FromResult(0))).ValueOrThrow();
            _clock.Now = _clock.Now.AddMilliseconds(1200);
            (await tx.CommitAsync()).ThrowIfFailure();
        }
        Assert.Equal("primary", await Who());
    }
}

/// <summary>The database invalidation bus when rows become visible out of id order, and when its database is gone.</summary>
public sealed class DatabaseCacheBusOrderTests : IAsyncLifetime
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"cl-data-bus-{Guid.NewGuid():N}.db");
    private readonly ManualClock _clock = new();
    private Database _db = null!;

    public Task InitializeAsync()
    {
        _db = Database.Create("bus", SqliteDataProvider.Instance, new DataConnectionConfig { Provider = "sqlite", Database = _file },
            new DatabaseOptions { Time = _clock }).ValueOrThrow();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_file); } catch (IOException) { }
    }

    /// <summary>A row of another node becoming visible with <paramref name="id"/>.</summary>
    private async Task CommitAsync(long id, string tag) =>
        (await _db.ExecuteSqlAsync(
            $"INSERT INTO {Sql.Identifier(DatabaseCacheBus.Table)} (id, node, tags, created_at) VALUES ({id}, {"other-node"}, {tag}, {_clock.Now})")).ValueOrThrow();

    [Fact]
    public async Task Failed_delivery_is_reported_and_retried()
    {
        await using var bus = new DatabaseCacheBus(_db);
        bus.Subscribe(_ => throw new InvalidOperationException());
        (await bus.PollAsync()).ValueOrThrow();
        await CommitAsync(1, "a");
        Assert.True((await bus.PollAsync()).IsFailure);
        List<string> received = [];
        bus.Subscribe(received.AddRange);
        Assert.Equal(1, (await bus.PollAsync()).ValueOrThrow());
        Assert.Equal(["a"], received);
    }

    [Fact]
    public async Task A_row_that_commits_after_a_higher_id_is_delivered_once_and_old_ids_are_not_read_forever()
    {
        await using var bus = new DatabaseCacheBus(_db);
        List<string> received = [];
        bus.Subscribe(received.AddRange);
        Assert.Equal(0, (await bus.PollAsync()).ValueOrThrow());

        await CommitAsync(11, "b");
        Assert.Equal(1, (await bus.PollAsync()).ValueOrThrow());

        await CommitAsync(10, "a");                                          // took its id first, committed last
        Assert.Equal(1, (await bus.PollAsync()).ValueOrThrow());
        Assert.Equal(["b", "a"], received);
        Assert.Equal(0, (await bus.PollAsync()).ValueOrThrow());             // nothing twice

        // Once id 11 has been known for the whole overlap, lower ids are no longer read.
        _clock.Now = _clock.Now.AddSeconds(11);
        Assert.Equal(0, (await bus.PollAsync()).ValueOrThrow());
        await CommitAsync(9, "too late");
        await CommitAsync(12, "c");
        Assert.Equal(1, (await bus.PollAsync()).ValueOrThrow());
        Assert.Equal(["b", "a", "c"], received);
    }

    [Fact]
    public async Task A_failing_poll_is_reported_through_the_scheduler_once_per_outage()
    {
        var provider = new FaultyProvider();
        var gone = Database.Create("gone", provider,
            new DataConnectionConfig { Provider = "faulty", Host = "localhost", Database = _file + ".gone", RetryCount = 0 }).ValueOrThrow();
        await using var goneLifetime = gone;
        provider.Source.OpenFaults = 1_000_000;                              // the server is unreachable from now on
        await using var scheduler = new DataScheduler();
        ConcurrentQueue<string> failures = new();
        var runs = 0;
        scheduler.JobCompleted += run =>
        {
            Interlocked.Increment(ref runs);
            if (run.Error is { } error) failures.Enqueue(error.Message + " " + error.Details);
        };
        await using var bus = new DatabaseCacheBus(gone);

        bus.Start(scheduler, TimeSpan.FromMilliseconds(20));
        for (var i = 0; i < 200 && Volatile.Read(ref runs) < 4; i++) await Task.Delay(25);

        Assert.True(Volatile.Read(ref runs) >= 4, "the poll job did not run");
        Assert.Contains("Cache bus poll", Assert.Single(failures));
    }
}

/// <summary>Background jobs of the hosted library: per-connection caches, and live <c>data</c> config changes.</summary>
public sealed class DataLibraryJobTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cl_data_jobs_" + Guid.NewGuid().ToString("N"));
    private LibraryManager _manager = null!;
    private DataLibrary _data = null!;
    private string _dataConfig = null!;

    private string File(string name) => Path.Combine(_root, name + ".db");

    public async Task InitializeAsync()
    {
        DataProviderRegistry.Register(new FaultyProvider()).ThrowIfFailure();
        var dir = Path.Combine(_root, "Libraries", "CL.Data");
        Directory.CreateDirectory(dir);
        _dataConfig = Path.Combine(dir, "config.data.json");
        var config = new JsonObject
        {
            ["enabled"] = true,
            ["defaultConnection"] = "Main",
            ["connections"] = new JsonObject
            {
                ["Main"] = new JsonObject { ["provider"] = "sqlite", ["database"] = File("main") },
                ["Own"] = new JsonObject { ["provider"] = "sqlite", ["database"] = File("own"), ["cacheEnabled"] = true },
                ["Rep"] = new JsonObject
                {
                    ["provider"] = "faulty", ["host"] = "localhost", ["database"] = File("rep"),
                    ["replicas"] = new JsonArray(new JsonObject { ["name"] = "r1", ["host"] = "r1" }),
                },
            },
        };
        await System.IO.File.WriteAllTextAsync(_dataConfig, config.ToJsonString());

        _manager = new LibraryManager(new EventBus()) { FrameworkRootPath = _root };
        await _manager.LoadLibraryAsync<SqliteDataLibrary>();
        await _manager.LoadLibraryAsync<DataLibrary>();
        await _manager.ConfigureAllAsync();
        await _manager.InitializeAllAsync();
        await _manager.StartAllAsync();
        _data = _manager.GetLibrary<DataLibrary>()!;
    }

    public async Task DisposeAsync()
    {
        await _manager.StopAllAsync();
        _manager.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* the logger may still hold its file */ }
    }

    private async Task UpdateAsync(string section, JsonNode config)
    {
        var result = await _manager.UpdateConfigAsync("CL.Data", section, config.ToJsonString(), changedBy: "test");
        Assert.True(result.Applied, result.ToString());
    }

    private string[] Jobs(string prefix) =>
        _data.Scheduler!.Jobs.Select(j => j.Name).Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).ToArray();

    private static async Task<bool> EventuallyAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (await condition()) return true;
            await Task.Delay(50);
        }
        return false;
    }

    /// <summary>Changes rows behind CL.Data's back (a raw connection does not invalidate the cache).</summary>
    private static async Task RawAsync(Database db, string sql) =>
        (await db.WithConnectionAsync(async (connection, _, ct) =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return await command.ExecuteNonQueryAsync(ct);
        })).ValueOrThrow();

    [Fact]
    public async Task A_connections_own_cache_gets_the_refresh_loop_and_the_invalidation_bus()
    {
        await UpdateAsync("data.cache", new JsonObject
        {
            ["enabled"] = false, ["invalidationBus"] = "Database", ["busConnection"] = "Main", ["busPollIntervalMs"] = 50,
        });
        Assert.Null(_data.Cache);
        var own = _data.Db("Own").ValueOrThrow();
        Assert.NotNull(own.Options.Cache);
        Assert.Null(_data.Db("Main").ValueOrThrow().Options.Cache);
        Assert.Single(Jobs("cache-refresh-"));
        Assert.Single(Jobs("cache-bus-"));

        (await own.ExecuteSqlAsync($"CREATE TABLE own_items (id INTEGER PRIMARY KEY, v TEXT)")).ValueOrThrow();

        // The invalidation bus: another node's write drops the result cached here.
        async Task<long> CountAsync() => (await own.Query<OwnItem>().WithCache().CountAsync()).ValueOrThrow();
        Assert.Equal(0L, await CountAsync());
        await RawAsync(own, "INSERT INTO own_items (v) VALUES ('a')");
        Assert.Equal(0L, await CountAsync());                                // still cached
        await using (var otherNode = new DatabaseCacheBus(_data.Db("Main").ValueOrThrow()))
            await otherNode.PublishAsync(["Own|*"]);
        Assert.True(await EventuallyAsync(async () => await CountAsync() == 1L), "the other node's invalidation never arrived");

        // The refresh loop: a warm query is read again in the background.
        var warm = new CachePolicy { Ttl = TimeSpan.FromMinutes(5), Refresh = TimeSpan.FromMilliseconds(200), InvalidateOnWrite = false };
        async Task<long> WarmCountAsync() => (await own.Query<OwnItem>().WithCache(warm).CountAsync()).ValueOrThrow();
        Assert.Equal(1L, await WarmCountAsync());
        await RawAsync(own, "INSERT INTO own_items (v) VALUES ('b')");
        Assert.True(await EventuallyAsync(async () => await WarmCountAsync() == 2L), "the warm query was never refreshed");
    }

    [Fact]
    public async Task A_data_change_moves_the_bus_to_the_reopened_connection_and_stops_removed_probes()
    {
        await UpdateAsync("data.cache", new JsonObject
        {
            ["enabled"] = true, ["invalidationBus"] = "Database", ["busConnection"] = "Main", ["busPollIntervalMs"] = 50,
        });
        var oldBus = Assert.Single(Jobs("cache-bus-"));
        Assert.Equal(["replica-probe-Rep"], Jobs("replica-probe-"));

        var config = JsonNode.Parse(System.IO.File.ReadAllText(_dataConfig))!;
        config["connections"]!["Main"]!["commandTimeoutSeconds"] = 5;        // the bus connection is reopened
        config["connections"]!.AsObject().Remove("Rep");                     // and the one with replicas removed
        await UpdateAsync("data", config);

        Assert.Empty(Jobs("replica-probe-"));
        var newBus = Assert.Single(Jobs("cache-bus-"));
        Assert.NotEqual(oldBus, newBus);                                     // a new bus, on the reopened Main

        // And it works: another node's invalidation still reaches the shared cache.
        var main = _data.Db("Main").ValueOrThrow();
        (await main.ExecuteSqlAsync($"CREATE TABLE own_items (id INTEGER PRIMARY KEY, v TEXT)")).ValueOrThrow();
        async Task<long> CountAsync() => (await main.Query<OwnItem>().WithCache().CountAsync()).ValueOrThrow();
        Assert.Equal(0L, await CountAsync());
        await RawAsync(main, "INSERT INTO own_items (v) VALUES ('a')");
        Assert.Equal(0L, await CountAsync());
        await using (var otherNode = new DatabaseCacheBus(main))
            await otherNode.PublishAsync(["Main|*"]);
        Assert.True(await EventuallyAsync(async () => await CountAsync() == 1L), "the other node's invalidation never arrived");
    }

    [Fact]
    public async Task A_connection_added_with_its_own_cache_is_wired_like_the_others()
    {
        await UpdateAsync("data.cache", new JsonObject
        {
            ["enabled"] = false, ["invalidationBus"] = "Database", ["busConnection"] = "Main", ["busPollIntervalMs"] = 50,
        });
        var config = JsonNode.Parse(System.IO.File.ReadAllText(_dataConfig))!;
        config["connections"]!["Extra"] = new JsonObject { ["provider"] = "sqlite", ["database"] = File("extra"), ["cacheEnabled"] = true };
        await UpdateAsync("data", config);

        Assert.Equal(2, Jobs("cache-refresh-").Length);                      // Own and Extra
        Assert.Single(Jobs("cache-bus-"));                                   // still the one bus

        var extra = _data.Db("Extra").ValueOrThrow();
        (await extra.ExecuteSqlAsync($"CREATE TABLE own_items (id INTEGER PRIMARY KEY, v TEXT)")).ValueOrThrow();
        async Task<long> CountAsync() => (await extra.Query<OwnItem>().WithCache().CountAsync()).ValueOrThrow();
        Assert.Equal(0L, await CountAsync());
        await RawAsync(extra, "INSERT INTO own_items (v) VALUES ('a')");
        Assert.Equal(0L, await CountAsync());
        await using (var otherNode = new DatabaseCacheBus(_data.Db("Main").ValueOrThrow()))
            await otherNode.PublishAsync(["Extra|*"]);
        Assert.True(await EventuallyAsync(async () => await CountAsync() == 1L), "the other node's invalidation never arrived");
    }
}

/// <summary>A table for the job tests.</summary>
[CL.Data.Table(Name = "own_items")]
public sealed class OwnItem
{
    /// <summary>Identity.</summary>
    [CL.Data.Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Value.</summary>
    [CL.Data.Column(Name = "v", Size = 40)] public string? Value { get; set; }
}
