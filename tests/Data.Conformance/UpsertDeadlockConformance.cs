using CL.Data;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Query;
using CL.Data.Schema;
using CL.Data.Sql;
using CL.Data.Writes;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>A counter under a string key, so new keys fall into gaps of the index.</summary>
[Table(Name = "dl_keys")]
public sealed class DeadlockKey
{
    /// <summary>Key.</summary>
    [Column(Primary = true, Size = 64)] public string Id { get; set; } = "";
    /// <summary>A counter.</summary>
    public int Value { get; set; }
}

/// <summary>Upserts under concurrency: deadlock victims run again, but never where that could apply a write twice.</summary>
public abstract class UpsertDeadlockConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private static DeadlockKey Row(string? id = null) => new() { Id = id ?? Guid.NewGuid().ToString("N"), Value = 1 };

    private async Task FreshAsync()
    {
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier("dl_keys")}")).ValueOrThrow();
        (await Db.Schema.SyncAsync<DeadlockKey>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
    }

    [SkippableFact]
    public async Task Concurrent_writers_of_different_new_keys_all_succeed()
    {
        RequireProvider();
        await FreshAsync();
        var keys = Db.Repository<DeadlockKey>();
        for (var round = 0; round < 10; round++)
        {
            var inserts = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => keys.InsertIgnoreAsync(Row()).AsTask()));
            Assert.All(inserts, r => Assert.Equal(InsertOutcome.Inserted, r.ValueOrThrow()));
            var upserts = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => keys.UpsertAsync(Row()).AsTask()));
            Assert.All(upserts, r => r.ValueOrThrow());
        }
        Assert.Equal(400L, (await Db.Query<DeadlockKey>().CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task A_counter_is_never_counted_twice()
    {
        RequireProvider();
        await FreshAsync();
        var keys = Db.Repository<DeadlockKey>();
        (await keys.InsertAsync(new DeadlockKey { Id = "hits" })).ValueOrThrow();

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => keys.UpsertWithIncrementsAsync(Row("hits"), [k => k.Value]).AsTask()));
        Assert.All(results, r => r.ValueOrThrow());
        Assert.Equal(20, (await keys.GetByIdAsync("hits")).ValueOrThrow()!.Value);
    }

    [SkippableFact]
    public async Task Counters_and_batches_of_new_keys_survive_deadlocks_without_counting_twice()
    {
        RequireProvider();
        await FreshAsync();
        // Thirty writers at once outlast the default three retries now and then; the test is about what a retry writes.
        await using var patient = Database.Create("patient", Fixture.Provider, new DataConnectionConfig
        {
            Provider = Db.Config.Provider,
            ConnectionString = Db.Config.ConnectionString,
            Database = Db.Config.Database,
            MySql = Db.Config.MySql,
            PostgreSql = Db.Config.PostgreSql,
            SqlServer = Db.Config.SqlServer,
            Sqlite = Db.Config.Sqlite,
            RetryCount = 10,
            RetryBaseDelayMs = 5,
        }).ValueOrThrow();
        var keys = patient.Repository<DeadlockKey>();
        for (var round = 0; round < 5; round++)
        {
            // Each new key is counted twice at the same time: one call inserts 1, the other adds 1.
            var ids = Enumerable.Range(0, 15).Select(_ => Guid.NewGuid().ToString("N")).ToList();
            var counted = await Task.WhenAll(ids.Concat(ids).Select(id => keys.UpsertWithIncrementsAsync(Row(id), [k => k.Value]).AsTask()));
            Assert.All(counted, r => r.ValueOrThrow());
            Assert.All((await Db.Query<DeadlockKey>().Where(k => ids.Contains(k.Id)).ToListAsync()).ValueOrThrow(), k => Assert.Equal(2, k.Value));

            var batches = await Task.WhenAll(Enumerable.Range(0, 15).Select(_ => keys.UpsertManyAsync([Row(), Row(), Row()]).AsTask()));
            Assert.All(batches, r => r.ValueOrThrow());
        }
        Assert.Equal(5L * (15 + 45), (await Db.Query<DeadlockKey>().CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task A_deadlocked_upsert_inside_a_transaction_reports_the_deadlock_so_the_block_runs_again()
    {
        RequireProvider();
        await FreshAsync();
        for (var round = 0; round < 5; round++)
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Db.InTransactionAsync(async (tx, ct) =>
            {
                var saved = await tx.Repository<DeadlockKey>().UpsertAsync(Row(), ct: ct);
                return saved.IsSuccess ? Result<bool>.Success(true) : saved.Error!;
            }, maxAttempts: 10).AsTask()));
            Assert.All(results, r => r.ValueOrThrow());
        }
        Assert.Equal(100L, (await Db.Query<DeadlockKey>().CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public void Only_upserts_that_cannot_apply_twice_are_repeated()
    {
        RequireProvider();
        var accessor = EntityAccessorRegistry.Get<DeadlockKey>().ValueOrThrow();
        bool Repeats(int rows, UpsertOptions? options) =>
            WritePlanner.Upsert(accessor, Enumerable.Range(0, rows).Select(_ => Row()).ToList(), Db.WriteContext, options).ValueOrThrow()
                .Single().RepeatOnDeadlock;

        var ignore = new UpsertOptions { IgnoreOnConflict = true };
        var increment = new UpsertOptions { IncrementProperties = [nameof(DeadlockKey.Value)] };
        // Every provider's upsert is one statement or runs in a transaction of its own, so all of them can run again.
        Assert.True(Repeats(1, ignore));
        Assert.True(Repeats(1, null));
        Assert.True(Repeats(2, ignore));
        Assert.True(Repeats(2, null));
        Assert.True(Repeats(1, increment));
    }
}
