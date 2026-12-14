using CL.Data;
using CL.Data.Errors;
using CL.Data.Migrations;
using CL.Data.Pipeline;
using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>Entity created by the conformance migrations.</summary>
[Table(Name = "mig_items")]
public sealed class MigrationItem
{
    /// <summary>Identity.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Name.</summary>
    [Column(Size = 50)] public string Name { get; set; } = "";
}

/// <summary>A migration built from delegates (tests).</summary>
public sealed class DelegateMigration(string appVersion, int order, string description,
    Func<IMigrationContext, CancellationToken, ValueTask<Result>> up,
    Func<IMigrationContext, CancellationToken, ValueTask<Result>>? down = null) : Migration(appVersion, order, description)
{
    /// <inheritdoc />
    public override bool CanRollback => down is not null;

    /// <inheritdoc />
    public override ValueTask<Result> UpAsync(IMigrationContext context, CancellationToken ct) => up(context, ct);

    /// <inheritdoc />
    public override ValueTask<Result> DownAsync(IMigrationContext context, CancellationToken ct) =>
        down is null ? base.DownAsync(context, ct) : down(context, ct);
}

/// <summary>Migrations: apply, record, filter by app version, roll back, checksum drift, failure atomicity.</summary>
public abstract class MigrationConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    /// <summary>Compares offline create SQL to the provider DDL and verifies an unchanged snapshot has no diff.</summary>
    [SkippableFact]
    public void Offline_model_snapshot_generates_the_same_create_ddl_and_an_empty_second_diff()
    {
        RequireProvider();
        var map = CL.Data.Mapping.EntityAccessorRegistry.Get<MigrationItem>().ValueOrThrow().Map;
        var snapshot = DataModelSnapshot.Capture(Db.Provider, Db.Config, [map]).ValueOrThrow();
        var baseline = new DataModelSnapshot(Db.Provider.Name, []);
        var script = snapshot.ScriptFrom(baseline, Db.Provider).ValueOrThrow();
        Assert.Equal(Db.Provider.Ddl.Generate(new CreateTableChange(snapshot.Tables.Single())), script.Tables.Single().Statements);
        Assert.True(snapshot.ScriptFrom(snapshot, Db.Provider).ValueOrThrow().IsEmpty);
    }

    private static async ValueTask<Result> Done<T>(ValueTask<Result<T>> work)
    {
        var result = await work;
        return result.IsFailure ? result.Error! : Result.Success();
    }

    private static IMigration CreateTable() => new DelegateMigration("1.0.0", 1, "create mig_items",
        (c, ct) => Done(c.SyncTableAsync<MigrationItem>(ct: ct)),
        (c, ct) => Done(c.ExecuteAsync($"DROP TABLE {Sql.Identifier("mig_items")}", ct)));

    private static IMigration Seed(string description = "seed first item") => new DelegateMigration("1.0.0", 2, description,
        (c, ct) => Done(c.Db.Repository<MigrationItem>().InsertAsync(new MigrationItem { Name = "first" }, ct)),
        (c, ct) => Done(c.ExecuteAsync($"DELETE FROM {Sql.Identifier("mig_items")} WHERE {Sql.Identifier("Name")} = {"first"}", ct)));

    private static IMigration AddColumn() => new DelegateMigration("1.1.0", 1, "add mig_items.Note",
        async (c, ct) =>
        {
            var table = (await c.ReadTableAsync("mig_items", ct: ct)).ValueOrThrow()!;
            return await c.ApplyAsync(new AddColumnChange("mig_items", table.Schema, new ColumnSchema("Note", table.Column("Name")!.StoreType, true)), ct);
        },
        async (c, ct) =>
        {
            var table = (await c.ReadTableAsync("mig_items", ct: ct)).ValueOrThrow()!;
            var without = table with { Columns = [.. table.Columns.Where(col => col.Name != "Note")] };
            return await c.ApplyAsync(new DropColumnChange("mig_items", table.Schema, "Note", without), ct);
        });

    private async Task ResetAsync()
    {
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier("mig_items")}")).ValueOrThrow();
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier("mig_failed")}")).ValueOrThrow();
        (await Db.Migrations([]).PendingAsync()).ValueOrThrow();   // creates the history table when missing
        (await Db.ExecuteSqlAsync($"DELETE FROM {Sql.Identifier(MigrationRunner.HistoryTable)}")).ValueOrThrow();
    }

    private async Task<TableSchema?> ItemsAsync() => (await Db.Provider.Introspector!.ReadTableAsync(Db, "mig_items")).ValueOrThrow();

    private sealed class MigrationBarrier : IDataInterceptor
    {
        private int _arrivals;
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask OnExecutedAsync(CommandContext context, Error? error)
        {
            if (context.InTransaction || !context.Spec.Sql.Contains(MigrationRunner.HistoryTable) ||
                !context.Spec.Sql.Contains("applied_at") || !context.Spec.Sql.StartsWith("SELECT", StringComparison.Ordinal)) return;
            if (Interlocked.Increment(ref _arrivals) == 2) _release.TrySetResult();
            await _release.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    [SkippableFact]
    public async Task Concurrent_sqlite_runners_execute_each_direction_once()
    {
        RequireProvider();
        Skip.If(Db.Provider.Name != "sqlite");
        await ResetAsync();
        int calls = 0;
        ValueTask<Result> Count(IMigrationContext context, CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            return ValueTask.FromResult(Result.Success());
        }
        var migration = new DelegateMigration("1.0.0", 1, "race", Count, Count);
        foreach (var up in new[] { true, false })
        {
            await using var db = Fixture.CreateDatabase(new DatabaseOptions { Interceptors = [new MigrationBarrier()] });
            calls = 0;
            var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                var runner = db.Migrations([migration]);
                return up ? await runner.MigrateAsync() : await runner.RollbackAsync(new MigrationVersion("0.0.0", 0));
            })));
            Assert.Equal(1, calls);
            Assert.Single(results.SelectMany(r => r.ValueOrThrow().Applied));
        }
    }

    private sealed class CommandReads : IDataInterceptor
    {
        public int Reads;
        public ValueTask<Error?> OnExecutingAsync(CommandContext context)
        {
            if (!context.IsWrite) Reads++;
            return ValueTask.FromResult<Error?>(null);
        }
    }

    [SkippableFact]
    public async Task Explicit_migration_changes_only_introspect_when_needed_and_report_the_change()
    {
        RequireProvider();
        await ResetAsync();
        (await Db.Migrations([CreateTable()]).MigrateAsync()).ValueOrThrow();
        var table = (await ItemsAsync())!;
        var reads = new CommandReads();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions { Interceptors = [reads] });
        var migration = new MigrationContext(db);
        var change = new AddColumnChange(table.Name, table.Schema, new ColumnSchema("Note", table.Column("Name")!.StoreType, true));
        (await migration.ApplyAsync(change)).ThrowIfFailure();
        Assert.Equal(db.Provider.Name == "sqlite", reads.Reads > 0);
        var failed = await migration.ApplyAsync(change); // duplicate column is a normal DDL failure
        Assert.Equal(DataErrors.SchemaSyncFailedCode, failed.Error!.Code);
        Assert.Contains(change.Describe(), failed.Error.Details);
    }

    [SkippableFact]
    public async Task Migrate_applies_in_order_and_records_history()
    {
        RequireProvider();
        await ResetAsync();
        var runner = Db.Migrations([AddColumn(), Seed(), CreateTable()]);   // registration order does not matter

        Assert.Equal(["1.0.0/001", "1.0.0/002", "1.1.0/001"], (await runner.PendingAsync()).ValueOrThrow().Select(p => p.Version.ToString()));
        var run = (await runner.MigrateAsync()).ValueOrThrow();
        Assert.Equal(3, run.Applied.Count);
        Assert.Empty((await runner.PendingAsync()).ValueOrThrow());
        Assert.Equal(3, (await runner.AppliedAsync()).ValueOrThrow().Count);
        Assert.NotNull((await ItemsAsync())!.Column("Note"));
        Assert.Equal(1L, (await Db.Query<MigrationItem>().CountAsync()).ValueOrThrow());

        Assert.Empty((await runner.MigrateAsync()).ValueOrThrow().Applied);   // idempotent
    }

    [SkippableFact]
    public async Task App_version_limits_what_runs()
    {
        RequireProvider();
        await ResetAsync();
        var runner = Db.Migrations([CreateTable(), Seed(), AddColumn()], new MigrationOptions { AppVersion = "1.0.5" });
        Assert.Equal(2, (await runner.MigrateAsync()).ValueOrThrow().Applied.Count);
        Assert.Null((await ItemsAsync())!.Column("Note"));
    }

    [SkippableFact]
    public async Task Rollback_reverts_newest_first()
    {
        RequireProvider();
        await ResetAsync();
        var runner = Db.Migrations([CreateTable(), Seed(), AddColumn()]);
        (await runner.MigrateAsync()).ValueOrThrow();

        var partial = (await runner.RollbackAsync(new MigrationVersion("1.0.0", 1))).ValueOrThrow();
        Assert.Equal(["1.1.0/001", "1.0.0/002"], partial.Applied.Select(v => v.ToString()));
        Assert.Null((await ItemsAsync())!.Column("Note"));
        Assert.Equal(0L, (await Db.Query<MigrationItem>().CountAsync()).ValueOrThrow());

        (await runner.RollbackAsync(new MigrationVersion("0.0.0", 0))).ValueOrThrow();
        Assert.Null(await ItemsAsync());
        Assert.Empty((await runner.AppliedAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Rollback_refuses_to_skip_an_unregistered_applied_migration()
    {
        RequireProvider();
        await ResetAsync();
        var complete = Db.Migrations([CreateTable(), Seed(), AddColumn()]);
        (await complete.MigrateAsync()).ValueOrThrow();

        var rollback = await Db.Migrations([CreateTable(), Seed()]).RollbackAsync(new MigrationVersion("1.0.0", 1));

        Assert.Equal(DataErrors.UnsupportedCode, rollback.Error?.Code);
        Assert.Equal(3, (await complete.AppliedAsync()).ValueOrThrow().Count);
        Assert.NotNull((await ItemsAsync())!.Column("Note"));
        Assert.Equal(1L, (await Db.Query<MigrationItem>().CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Rollback_refuses_irreversible_migrations_and_checksums_detect_edits()
    {
        RequireProvider();
        await ResetAsync();
        var irreversible = new DelegateMigration("1.0.0", 3, "no way back", (c, ct) => ValueTask.FromResult(Result.Success()));
        (await Db.Migrations([CreateTable(), Seed(), irreversible]).MigrateAsync()).ValueOrThrow();

        var differentBody = new DelegateMigration("1.0.0", 3, "no way back", (_, _) => throw new InvalidOperationException());
        var unchanged = await Db.Migrations([CreateTable(), Seed(), differentBody]).MigrateAsync();
        Assert.Empty(unchanged.ValueOrThrow().ChecksumChanged);

        var refused = await Db.Migrations([CreateTable(), Seed(), irreversible]).RollbackAsync(new MigrationVersion("0.0.0", 0));
        Assert.True(refused.IsFailure);
        Assert.Equal(DataErrors.UnsupportedCode, refused.Error!.Code);
        Assert.NotNull(await ItemsAsync());   // nothing was rolled back

        var edited = Db.Migrations([CreateTable(), Seed("seed the first item (edited)"), irreversible]);
        var applied = (await edited.AppliedAsync()).ValueOrThrow();
        Assert.True(Assert.Single(applied, a => a.Id == "1.0.0/002").ChecksumChanged);
        Assert.Equal(["1.0.0/002"], (await edited.MigrateAsync()).ValueOrThrow().ChecksumChanged);
    }

    [SkippableFact]
    public async Task Cancelled_delegate_returns_a_failure_without_history()
    {
        RequireProvider();
        await ResetAsync();
        using var source = new CancellationTokenSource();
        var runner = Db.Migrations([new DelegateMigration("2.0.0", 1, "cancel", (_, ct) =>
        {
            source.Cancel();
            throw new OperationCanceledException(ct);
        })]);
        var result = await runner.MigrateAsync(ct: source.Token);
        Assert.Equal(DataErrors.CancelledCode, result.Error!.Code);
        Assert.Empty((await runner.AppliedAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Failed_ddl_migration_does_not_leave_pre_ddl_rows_cached()
    {
        RequireProvider();
        await ResetAsync();
        using var cache = new CL.Data.Caching.DataCache();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions { Cache = cache });
        var failing = new DelegateMigration("2.0.0", 1, "implicit commit", async (c, ct) =>
        {
            Assert.Equal(0L, (await db.Query<MigrationItem>().WithCache().CountAsync(ct)).ValueOrThrow());
            (await c.Db.Repository<MigrationItem>().InsertAsync(new MigrationItem { Name = "before DDL" }, ct)).ValueOrThrow();
            (await c.ExecuteAsync($"CREATE TABLE {Sql.Identifier("mig_failed")} (id INT NOT NULL)", ct)).ValueOrThrow();
            return DataErrors.Validation("after DDL");
        });
        var runner = db.Migrations([CreateTable(), failing]);
        var failure = (await runner.MigrateAsync()).Error!;
        Assert.Equal(DataErrors.ValidationCode, failure.InnerError?.Code);
        var durable = (await db.Query<MigrationItem>().CountAsync()).ValueOrThrow();
        Assert.Equal(db.Provider.Ddl.TransactionalDdl ? 0L : 1L, durable);
        Assert.Equal(durable, (await db.Query<MigrationItem>().WithCache().CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Failed_migration_is_not_recorded_and_rolls_back_where_ddl_is_transactional()
    {
        RequireProvider();
        await ResetAsync();
        var failing = new DelegateMigration("2.0.0", 1, "fails halfway", async (c, ct) =>
        {
            var created = await c.ExecuteAsync($"CREATE TABLE {Sql.Identifier("mig_failed")} ({Sql.Identifier("Id")} INT NOT NULL)", ct);
            if (created.IsFailure) return created.Error!;
            return DataErrors.Validation("boom");
        });
        var runner = Db.Migrations([CreateTable(), failing]);

        var run = await runner.MigrateAsync();
        Assert.True(run.IsFailure);
        Assert.Equal(DataErrors.MigrationFailedCode, run.Error!.Code);
        Assert.Equal(["1.0.0/001"], (await runner.AppliedAsync()).ValueOrThrow().Select(a => a.Id));   // the first stays applied
        Assert.Equal("2.0.0/001", Assert.Single((await runner.PendingAsync()).ValueOrThrow()).Version.ToString());
        if (Db.Provider.Ddl.TransactionalDdl)
            Assert.Null((await Db.Provider.Introspector!.ReadTableAsync(Db, "mig_failed")).ValueOrThrow());
    }
}
