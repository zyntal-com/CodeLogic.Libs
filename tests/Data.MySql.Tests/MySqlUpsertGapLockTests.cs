using CL.Data;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Query;
using CL.Data.Schema;
using CL.Data.Sql;
using CL.Data.Writes;
using CodeLogic.Core.Results;
using Data.Conformance;

namespace Data.MySql.Tests;

/// <summary>A counter with an int identity, found by a unique code that may be missing.</summary>
[Table(Name = "gap_slots")]
public sealed class GapSlot
{
    /// <summary>Key.</summary>
    [Column(Primary = true, AutoIncrement = true)] public int Id { get; set; }
    /// <summary>The conflict key.</summary>
    [Column(Size = 40, Unique = true)] public string? Code { get; set; }
    /// <summary>A counter.</summary>
    public int Hits { get; set; }
}

/// <summary>
/// Upserts and insert-ignore insert first, so they lock no gap: concurrent new keys succeed without a single retry.
/// </summary>
[Collection("mysql")]
public sealed class MySqlUpsertGapLockTests(MySqlFixture fixture) : ConformanceSuite(fixture)
{
    private static DeadlockKey Row(string? id = null) => new() { Id = id ?? Guid.NewGuid().ToString("N"), Value = 1 };

    private async Task<Database> ImpatientAsync()
    {
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier("dl_keys")}")).ValueOrThrow();
        (await Db.Schema.SyncAsync<DeadlockKey>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
        return Database.Create("impatient", Fixture.Provider, new DataConnectionConfig
        {
            Provider = Db.Config.Provider,
            ConnectionString = Db.Config.ConnectionString,
            Database = Db.Config.Database,
            MySql = Db.Config.MySql,
            RetryCount = 0,   // a deadlock would fail the call
        }).ValueOrThrow();
    }

    [SkippableFact]
    public async Task Concurrent_new_keys_succeed_without_a_retry()
    {
        RequireProvider();
        await using var impatient = await ImpatientAsync();
        var keys = impatient.Repository<DeadlockKey>();
        for (var round = 0; round < 10; round++)
        {
            var inserts = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => keys.InsertIgnoreAsync(Row()).AsTask()));
            Assert.All(inserts, r => Assert.Equal(InsertOutcome.Inserted, r.ValueOrThrow()));
            var upserts = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => keys.UpsertAsync(Row()).AsTask()));
            Assert.All(upserts, r => r.ValueOrThrow());
            var batches = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => keys.UpsertManyAsync([Row(), Row(), Row()]).AsTask()));
            Assert.All(batches, r => r.ValueOrThrow());

            // Each new key is counted twice at the same time: one call inserts 1, the other adds 1.
            var ids = Enumerable.Range(0, 15).Select(_ => Guid.NewGuid().ToString("N")).ToList();
            var counted = await Task.WhenAll(ids.Concat(ids).Select(id => keys.UpsertWithIncrementsAsync(Row(id), [k => k.Value]).AsTask()));
            Assert.All(counted, r => r.ValueOrThrow());
            Assert.All((await Db.Query<DeadlockKey>().Where(k => ids.Contains(k.Id)).ToListAsync()).ValueOrThrow(), k => Assert.Equal(2, k.Value));
        }
        Assert.Equal(10L * (30 + 30 + 30 + 15), (await Db.Query<DeadlockKey>().CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Concurrent_new_keys_inside_transactions_succeed_at_the_first_attempt()
    {
        RequireProvider();
        await using var impatient = await ImpatientAsync();
        for (var round = 0; round < 5; round++)
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => impatient.InTransactionAsync(async (tx, ct) =>
            {
                var saved = await tx.Repository<DeadlockKey>().UpsertAsync(Row(), ct: ct);
                if (saved.IsFailure) return saved.Error!;
                var ignored = await tx.Repository<DeadlockKey>().InsertIgnoreAsync(Row(), ct);
                return ignored.IsSuccess ? Result<bool>.Success(true) : ignored.Error!;
            }, maxAttempts: 1).AsTask()));
            Assert.All(results, r => r.ValueOrThrow());
        }
        Assert.Equal(200L, (await Db.Query<DeadlockKey>().CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Insert_ignore_tells_new_rows_from_duplicates()
    {
        RequireProvider();
        await using var impatient = await ImpatientAsync();
        var keys = impatient.Repository<DeadlockKey>();
        Assert.Equal(InsertOutcome.Inserted, (await keys.InsertIgnoreAsync(Row("once"))).ValueOrThrow());
        Assert.Equal(InsertOutcome.Duplicate, (await keys.InsertIgnoreAsync(new DeadlockKey { Id = "once", Value = 9 })).ValueOrThrow());
        Assert.Equal(1, (await keys.GetByIdAsync("once")).ValueOrThrow()!.Value);

        // An upsert that changes nothing, then one that does.
        (await keys.UpsertAsync(Row("once"))).ValueOrThrow();
        (await keys.UpsertAsync(new DeadlockKey { Id = "once", Value = 5 })).ValueOrThrow();
        Assert.Equal(5, (await keys.GetByIdAsync("once")).ValueOrThrow()!.Value);
    }

    [SkippableFact]
    public async Task An_int_identity_loses_no_values_to_duplicates_and_a_null_key_always_inserts()
    {
        RequireProvider();
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier("gap_slots")}")).ValueOrThrow();
        (await Db.Schema.SyncAsync<GapSlot>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
        var slots = Db.Repository<GapSlot>();
        var byCode = new UpsertOptions { ConflictProperties = [nameof(GapSlot.Code)], IncrementProperties = [nameof(GapSlot.Hits)] };

        for (var i = 0; i < 5; i++) (await slots.UpsertAsync(new GapSlot { Code = "a", Hits = 1 }, byCode)).ValueOrThrow();
        (await slots.UpsertAsync(new GapSlot { Code = "b", Hits = 1 }, byCode)).ValueOrThrow();
        (await slots.UpsertAsync(new GapSlot { Code = null, Hits = 1 }, byCode)).ValueOrThrow();
        (await slots.UpsertAsync(new GapSlot { Code = null, Hits = 1 }, byCode)).ValueOrThrow();

        var rows = (await Db.Query<GapSlot>().OrderBy(s => s.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal([(1, "a", 5), (2, "b", 1), (3, null, 1), (4, null, 1)], rows.Select(s => (s.Id, s.Code, s.Hits)));
    }
}
