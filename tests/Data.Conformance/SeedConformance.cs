using CL.Data;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Seeding;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>Reference data seeded by the conformance suite.</summary>
[Table(Name = "conf_roles")]
public sealed class SeedRole
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Name.</summary>
    [Column(Size = 50)] public string Name { get; set; } = "";
}

/// <summary>Seeds: run once, re-run on a version bump, in order, atomically.</summary>
public abstract class SeedConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private sealed class DelegateSeed(string id, int order, Func<Database, CancellationToken, ValueTask<Result>> run, int version = 1)
        : DataSeed(id, order, version)
    {
        public override ValueTask<Result> SeedAsync(Database db, CancellationToken ct) => run(db, ct);
    }

    private async Task ResetAsync()
    {
        (await Db.Admin.DropTableAsync<SeedRole>()).ThrowIfFailure();
        (await Db.Schema.SyncAsync<SeedRole>(new SchemaSyncOptions { Force = true })).ValueOrThrow();
        (await Db.Seeds([]).RunAsync()).ValueOrThrow();   // creates the history table
        (await Db.ExecuteSqlAsync($"DELETE FROM {Sql.Identifier(SeedRunner.HistoryTable)}")).ValueOrThrow();
    }

    private sealed class HistoryReadBarrier : CL.Data.Pipeline.IDataInterceptor
    {
        private int _arrivals;
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask OnExecutedAsync(CL.Data.Pipeline.CommandContext context, Error? error)
        {
            if (context.InTransaction || !context.Spec.Sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                || !context.Spec.Sql.Contains(SeedRunner.HistoryTable) || !context.Spec.Sql.Contains("version")) return;
            if (Interlocked.Increment(ref _arrivals) == 2) _release.TrySetResult();
            await _release.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    [SkippableFact]
    public async Task Concurrent_sqlite_runners_apply_a_seed_once_after_both_read_the_old_version()
    {
        RequireProvider();
        Skip.If(Db.Provider.Name != "sqlite");
        await ResetAsync();
        var barrier = new HistoryReadBarrier();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions { Interceptors = [barrier] });
        var seed = new DelegateSeed("race", 1, async (scope, ct) =>
        {
            var result = await scope.ExecuteSqlAsync($"INSERT INTO conf_roles (Id, Name) VALUES (9, 'once')", ct);
            return result.IsFailure ? result.Error! : Result.Success();
        });
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            (await db.Seeds([seed]).RunAsync()).ValueOrThrow())));
        Assert.Single(results.SelectMany(r => r.Applied));
        Assert.Single(results.SelectMany(r => r.UpToDate));
        Assert.Equal(["once"], await NamesAsync());
    }

    private async Task<string[]> NamesAsync() => (await Db.Query<SeedRole>().OrderBy(r => r.Id).ToListAsync()).ValueOrThrow().Select(r => r.Name).ToArray();

    [SkippableFact]
    public async Task Applied_seeds_publish_an_event()
    {
        RequireProvider();
        await ResetAsync();
        var seen = new System.Collections.Concurrent.ConcurrentQueue<CL.Data.Events.DataEvent>();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions { Events = seen.Enqueue });
        var seed = DataSeed.Rows<SeedRole>("roles-event", [new() { Id = 7, Name = "evented" }]);
        (await db.Seeds([seed]).RunAsync()).ValueOrThrow();
        (await db.Seeds([seed]).RunAsync()).ValueOrThrow();                 // up to date: no second event
        var applied = Assert.Single(seen.OfType<CL.Data.Events.SeedAppliedEvent>());
        Assert.Equal(("roles-event", db.Name), (applied.Seed, applied.ConnectionId));
    }

    [SkippableFact]
    public async Task Seeds_run_once_and_again_after_a_version_bump()
    {
        RequireProvider();
        await ResetAsync();
        var v1 = DataSeed.Rows<SeedRole>("roles", [new() { Id = 1, Name = "admin" }, new() { Id = 2, Name = "user" }]);

        Assert.Equal(["roles"], (await Db.Seeds([v1]).RunAsync()).ValueOrThrow().Applied);
        Assert.Equal(["admin", "user"], await NamesAsync());

        (await Db.ExecuteSqlAsync($"UPDATE conf_roles SET {Sql.Identifier("Name")} = {"edited"} WHERE {Sql.Identifier("Id")} = {1}")).ValueOrThrow();
        var again = (await Db.Seeds([v1]).RunAsync()).ValueOrThrow();
        Assert.Equal(["roles"], again.UpToDate);
        Assert.Equal(["edited", "user"], await NamesAsync());   // not re-applied

        var v2 = DataSeed.Rows<SeedRole>("roles", [new() { Id = 1, Name = "administrator" }, new() { Id = 2, Name = "user" }, new() { Id = 3, Name = "guest" }], version: 2);
        Assert.Equal(["roles"], (await Db.Seeds([v2]).RunAsync()).ValueOrThrow().Applied);
        Assert.Equal(["administrator", "user", "guest"], await NamesAsync());
    }

    [SkippableFact]
    public async Task Seeds_run_in_order_and_failures_roll_back()
    {
        RequireProvider();
        await ResetAsync();
        var roles = DataSeed.Rows<SeedRole>("roles", [new() { Id = 1, Name = "admin" }], order: 1);
        var dependent = new DelegateSeed("upper", 2, async (db, ct) =>
        {
            var admin = (await db.Repository<SeedRole>().GetByIdAsync(1, ct)).ValueOrThrow()!;   // needs the earlier seed
            admin.Name = admin.Name.ToUpperInvariant();
            var updated = await db.Repository<SeedRole>().UpdateAsync(admin, ct);
            return updated.IsFailure ? updated.Error! : Result.Success();
        });
        var failing = new DelegateSeed("broken", 3, async (db, ct) =>
        {
            (await db.Repository<SeedRole>().InsertAsync(new SeedRole { Id = 9, Name = "partial" }, ct)).ValueOrThrow();
            return DataErrors.Validation("boom");
        });

        var run = await Db.Seeds([failing, dependent, roles]).RunAsync();   // registration order does not matter
        Assert.True(run.IsFailure);
        Assert.Equal(["ADMIN"], await NamesAsync());                         // the failed seed's insert was rolled back

        var retry = (await Db.Seeds([roles, dependent, DataSeed.Rows<SeedRole>("broken", [new() { Id = 9, Name = "fixed" }], order: 3)]).RunAsync()).ValueOrThrow();
        Assert.Equal(["broken"], retry.Applied);                             // only the unrecorded seed runs again
        Assert.Equal(["ADMIN", "fixed"], await NamesAsync());
    }
}
