using System.Data.Common;
using CL.Data.Configuration;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Providers;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

namespace Data.Sqlite.Tests;

/// <summary>Retries and the circuit breaker, driven by a SQLite provider with injected faults.</summary>
public sealed class ResilienceTests : IAsyncLifetime
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"cl-data-res-{Guid.NewGuid():N}.db");
    private readonly List<Database> _created = [];

    private (Database Db, FaultySource Source) Create(int retries = 2, int breakerThreshold = 0, ManualClock? clock = null)
    {
        var provider = new FaultyProvider();
        var db = Database.Create("res", provider, new DataConnectionConfig
        {
            Provider = "faulty",
            Host = "localhost",
            Database = _file,
            RetryCount = retries,
            RetryBaseDelayMs = 0,
            CircuitBreakerThreshold = breakerThreshold,
            CircuitBreakSeconds = 30,
        }, new DatabaseOptions { Time = clock ?? (TimeProvider)TimeProvider.System }).ValueOrThrow();
        _created.Add(db);
        return (db, provider.Source);
    }

    public async Task InitializeAsync()
    {
        var (db, _) = Create();
        (await db.ExecuteSqlAsync($"CREATE TABLE res_items (v TEXT NOT NULL)")).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw(
            "CREATE TRIGGER res_fault BEFORE INSERT ON res_items BEGIN " +
            "SELECT RAISE(ABORT, 'cl_fault_deadlock') WHERE NEW.v = 'deadlock'; " +
            "SELECT RAISE(ABORT, 'cl_fault_transient') WHERE NEW.v = 'transient'; END"))).ValueOrThrow();
    }

    public async Task DisposeAsync()
    {
        foreach (var db in _created) await db.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_file); } catch (IOException) { }
    }

    private static Task<Result<int>> Insert(Database db, string value) =>
        db.ExecuteSqlAsync($"INSERT INTO res_items (v) VALUES ({value})").AsTask();

    private static async Task<long> Count(Database db) =>
        (await db.SqlScalarAsync<long>($"SELECT COUNT(*) FROM res_items")).ValueOrThrow();

    [Fact]
    public async Task Reads_and_writes_retry_when_the_connection_cannot_be_opened()
    {
        var (db, source) = Create(retries: 2);
        source.OpenFaults = 2;
        Assert.Equal(0L, await Count(db));
        Assert.Equal(3, source.Opens);

        source.OpenFaults = 2;
        (await Insert(db, "a")).ValueOrThrow();
        Assert.Equal(1L, await Count(db));                                   // written exactly once

        source.OpenFaults = 5;                                               // more faults than retries
        var failed = await Insert(db, "b");
        Assert.Equal(DataErrors.UnavailableCode, failed.Error!.Code);        // the CL.Data error, not a wrapper
    }

    [Fact]
    public async Task An_autocommitted_prefix_is_never_replayed()
    {
        var (db, _) = Create();
        var result = await db.ExecuteSqlAsync(SqlText.Raw(
            "INSERT INTO res_items VALUES ('prefix'); INSERT INTO res_items VALUES ('deadlock')"));
        Assert.Equal(DataErrors.DeadlockCode, result.Error!.Code);
        Assert.Equal(1L, await Count(db));
    }

    [Fact]
    public async Task Transaction_callback_that_already_committed_is_never_replayed()
    {
        var (db, _) = Create();
        var result = await db.InTransactionAsync(async (tx, ct) =>
        {
            (await Insert(tx.Db, "prefix")).ValueOrThrow();
            (await tx.CommitAsync(ct)).ThrowIfFailure();
            return (Result)DataErrors.Deadlock();
        });
        Assert.True(result.IsFailure);
        Assert.Equal(1L, await Count(db));
    }

    [Fact]
    public async Task Replaying_a_callback_requires_a_successful_rollback()
    {
        var (db, _) = Create();
        int calls = 0;
        var result = await db.InTransactionAsync(async (tx, ct) =>
        {
            (await Insert(tx.Db, "prefix")).ValueOrThrow();
            return ++calls == 1 ? DataErrors.LockTimeout() : Result.Success();
        });
        result.ThrowIfFailure();
        Assert.Equal(2, calls);
        Assert.Equal(1L, await Count(db));
    }

    [Fact]
    public async Task Writes_are_never_retried_after_dispatch()
    {
        var (db, source) = Create(retries: 2);
        var before = source.Opens;
        var deadlock = await Insert(db, "deadlock");                        // no proof the entire command was rolled back
        Assert.Equal(DataErrors.DeadlockCode, deadlock.Error!.Code);
        Assert.Equal(before + 1, source.Opens);

        before = source.Opens;
        var transient = await Insert(db, "transient");                      // outcome unknown: never retried
        Assert.Equal(DataErrors.ProviderErrorCode, transient.Error!.Code);
        Assert.Equal(before + 1, source.Opens);
    }

    [Fact]
    public async Task Raw_queries_that_write_are_not_retried_once_sent()
    {
        var (db, source) = Create(retries: 2);
        var before = source.Opens;
        var returning = await db.SqlQueryAsync<string>($"INSERT INTO res_items (v) VALUES ({"transient"}) RETURNING v");
        Assert.Equal(DataErrors.ProviderErrorCode, returning.Error!.Code);
        Assert.Equal(before + 1, source.Opens);                              // outcome unknown: a retry could insert twice

        before = source.Opens;
        var marked = await db.SqlScalarAsync<long>($"SELECT COUNT(*) FROM cl_fault_transient", SqlIntent.Write);
        Assert.True(marked.IsFailure);
        Assert.Equal(before + 1, source.Opens);                              // marked as a write: same rule
    }

    [Fact]
    public async Task Transient_read_failures_retry_but_permanent_ones_do_not()
    {
        var (db, source) = Create(retries: 2);
        var before = source.Opens;
        var transient = await db.SqlScalarAsync<long>($"SELECT COUNT(*) FROM cl_fault_transient");
        Assert.True(transient.IsFailure);
        Assert.Equal(before + 3, source.Opens);

        before = source.Opens;
        Assert.True((await db.SqlScalarAsync<long>($"SELECT COUNT(*) FROM no_such_table")).IsFailure);
        Assert.Equal(before + 1, source.Opens);
    }

    [Fact]
    public async Task Nothing_retries_inside_a_transaction()
    {
        var (db, source) = Create(retries: 3);
        var tx = (await db.BeginTransactionAsync()).ValueOrThrow();
        await using (tx)
        {
            var opens = source.Opens;
            var result = await tx.Db.ExecuteSqlAsync($"INSERT INTO res_items (v) VALUES ({"deadlock"})");
            Assert.Equal(DataErrors.DeadlockCode, result.Error!.Code);
            Assert.Equal(opens, source.Opens);
        }
    }

    [Fact]
    public async Task The_breaker_opens_after_node_failures_and_recovers_after_the_break()
    {
        var clock = new ManualClock();
        var (db, source) = Create(retries: 0, breakerThreshold: 2, clock: clock);
        source.OpenFaults = int.MaxValue;
        Assert.Equal(DataErrors.UnavailableCode, (await Insert(db, "x")).Error!.Code);
        Assert.Equal(DataErrors.UnavailableCode, (await Insert(db, "x")).Error!.Code);
        Assert.False(db.Primary.IsHealthy);

        var opens = source.Opens;
        Assert.Equal(DataErrors.CircuitOpenCode, (await Insert(db, "x")).Error!.Code);
        Assert.Equal(opens, source.Opens);                                   // failed fast, nothing sent

        // Deadlocks and constraint errors are not node failures and never open the circuit.
        source.OpenFaults = 0;
        clock.Now = clock.Now.AddSeconds(31);
        (await Insert(db, "ok")).ValueOrThrow();                             // the trial call closes it again
        Assert.True(db.Primary.IsHealthy);
        for (var i = 0; i < 5; i++) Assert.Equal(DataErrors.DeadlockCode, (await Insert(db, "deadlock")).Error!.Code);
        Assert.True(db.Primary.IsHealthy);
    }
}
