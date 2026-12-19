using CL.Data;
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
    public void Only_upserts_that_cannot_apply_twice_are_repeated()
    {
        RequireProvider();
        var accessor = EntityAccessorRegistry.Get<DeadlockKey>().ValueOrThrow();
        bool Repeats(int rows, UpsertOptions? options) =>
            WritePlanner.Upsert(accessor, Enumerable.Range(0, rows).Select(_ => Row()).ToList(), Db.WriteContext, options).ValueOrThrow()
                .Single().RepeatOnDeadlock;

        var ignore = new UpsertOptions { IgnoreOnConflict = true };
        var increment = new UpsertOptions { IncrementProperties = [nameof(DeadlockKey.Value)] };
        Assert.True(Repeats(1, ignore));
        Assert.True(Repeats(1, null));
        // MySQL writes several statements for these, each committed on its own.
        var atomic = Fixture.Provider.Dialect.UpsertIsAtomic(2, ignoreOnConflict: true);
        Assert.Equal(atomic, Repeats(2, ignore));
        Assert.Equal(atomic, Repeats(2, null));
        Assert.Equal(atomic, Repeats(1, increment));
        Assert.Equal(Fixture.Provider.GetType().Name.StartsWith("MySql", StringComparison.Ordinal), !atomic);
    }
}
