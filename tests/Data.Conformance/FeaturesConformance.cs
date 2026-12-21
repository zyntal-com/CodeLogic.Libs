using CL.Data;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Query;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>Durations beyond what the databases' time types hold.</summary>
[Table(Name = "f_spans")]
public sealed class FSpan
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>A duration stored as ticks.</summary>
    [Column(Converter = typeof(CL.Data.Mapping.Conversion.TimeSpanTicksConverter))] public TimeSpan Length { get; set; }
}

/// <summary>Tasks: at most one open task per code (a unique partial index).</summary>
[Table(Name = "f_partial")]
public sealed class FPartial
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Unique among open rows.</summary>
    [Column(Size = 20), Index(Name = "ux_f_partial_open", Unique = true, Filter = "\"State\" = 1")] public string Code { get; set; } = "";
    /// <summary>1 = open.</summary>
    public int State { get; set; }
}

/// <summary>Texts with a full-text index.</summary>
[Table(Name = "f_text")]
public sealed class FText
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Searched text.</summary>
    [Column(Size = 500), Index(Name = "ft_f_text_body", FullText = true)] public string Body { get; set; } = "";
}

/// <summary>What a member may do.</summary>
[Flags]
public enum FPermission
{
    /// <summary>Nothing.</summary>
    None = 0,
    /// <summary>Read.</summary>
    Read = 1,
    /// <summary>Write.</summary>
    Write = 2,
    /// <summary>Administer.</summary>
    Admin = 4,
}

/// <summary>Members with a set of permissions stored as bits.</summary>
[Table(Name = "f_members")]
public sealed class FMember
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Name, with stray spaces.</summary>
    [Column(Size = 40)] public string Name { get; set; } = "";
    /// <summary>Permission bits.</summary>
    public FPermission Permissions { get; set; }
    /// <summary>Plain bits.</summary>
    public int Bits { get; set; }
}

/// <summary>Features added after the seventh audit, on every database.</summary>
public abstract partial class FeaturesConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private static CL.Data.Mapping.EntityMap Map<T>() => CL.Data.Mapping.EntityAccessorRegistry.Get<T>().ValueOrThrow().Map;

    private async Task DropAsync(string table) =>
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier(table)}")).ValueOrThrow();

    private async Task FreshAsync<T>()
    {
        await DropAsync(Map<T>().GetNames(Db.NamingPolicy).Table);
        (await Db.Schema.SyncAsync<T>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
    }

    private async Task SeedItemsAsync(int count = 3)
    {
        await FreshAsync<R7Item>();
        (await Db.Repository<R7Item>().InsertManyAsync(Enumerable.Range(1, count)
            .Select(i => new R7Item { Id = i, Code = "c" + i, Age = i * 10, Score = i % 2 == 0 ? null : i, Balance = i, Ratio = i }).ToList())).ValueOrThrow();
    }

    [SkippableFact]
    public async Task A_set_based_write_without_a_filter_needs_AllRows()
    {
        RequireProvider();
        await SeedItemsAsync();
        Assert.Equal(DataErrors.ValidationCode, (await Db.Query<R7Item>().UpdateAsync(x => new R7Item { Age = 1 })).Error?.Code);
        Assert.Equal(DataErrors.ValidationCode, (await Db.Query<R7Item>().DeleteAsync()).Error?.Code);
        Assert.Equal(DataErrors.ValidationCode, (await Db.Query<R7Item>().UpdateAndGetAsync(x => new R7Item { Age = 1 })).Error?.Code);
        Assert.Equal(3L, (await Db.Query<R7Item>().Where(x => x.Age > 1).CountAsync()).ValueOrThrow());

        Assert.Equal(1, (await Db.Query<R7Item>().Where(x => x.Id == 1).UpdateAsync(x => new R7Item { Age = 1 })).ValueOrThrow());
        // A batch delete is limited by Take, which is a statement of intent too.
        Assert.Equal(1, (await Db.Query<R7Item>().OrderBy(x => x.Id).Take(1).DeleteAsync()).ValueOrThrow());
        Assert.Equal(2, (await Db.Query<R7Item>().AllRows().UpdateAsync(x => new R7Item { Age = 5 })).ValueOrThrow());
        Assert.Equal(2, (await Db.Query<R7Item>().AllRows().DeleteAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Single_expects_exactly_one_row()
    {
        RequireProvider();
        await SeedItemsAsync();
        Assert.Equal(2, (await Db.Query<R7Item>().SingleAsync(x => x.Code == "c2")).ValueOrThrow().Id);
        Assert.Null((await Db.Query<R7Item>().SingleOrDefaultAsync(x => x.Code == "none")).ValueOrThrow());
        Assert.Equal(DataErrors.NotFoundCode, (await Db.Query<R7Item>().SingleAsync(x => x.Code == "none")).Error?.Code);
        Assert.Equal(DataErrors.ValidationCode, (await Db.Query<R7Item>().SingleOrDefaultAsync(x => x.Age > 10)).Error?.Code);
        Assert.Equal(DataErrors.ValidationCode, (await Db.Query<R7Item>().SingleAsync()).Error?.Code);
    }

    [SkippableFact]
    public async Task Raw_sql_takes_lists_and_nested_fragments()
    {
        RequireProvider();
        await SeedItemsAsync(5);
        int[] ids = [1, 3, 5, 99];
        var some = (await Db.SqlQueryAsync<int>($"SELECT {Sql.Identifier("Id")} FROM r7_items WHERE {Sql.Identifier("Id")} IN {Sql.In(ids)} ORDER BY 1")).ValueOrThrow();
        Assert.Equal([1, 3, 5], some);
        string[] codes = ["c1", "x'); DROP TABLE r7_items; --"];
        Assert.Equal(1, (await Db.SqlScalarAsync<int>($"SELECT COUNT(*) FROM r7_items WHERE {Sql.Identifier("Code")} IN {Sql.In(codes)}")).ValueOrThrow());
        // An empty list is valid SQL and matches nothing.
        Assert.Equal(0, (await Db.SqlScalarAsync<int>($"SELECT COUNT(*) FROM r7_items WHERE {Sql.Identifier("Id")} IN {Sql.In(Array.Empty<int>())}")).ValueOrThrow());
        Assert.Equal(0, (await Db.SqlScalarAsync<int>($"SELECT COUNT(*) FROM r7_items WHERE {Sql.Identifier("Code")} IN {Sql.In(Array.Empty<string>())}")).ValueOrThrow());

        // Fragments compose; their values stay parameters and are numbered after the outer ones.
        var minimum = 20;
        SqlText old = $"{Sql.Identifier("Age")} >= {minimum}";
        SqlText listed = $"{Sql.Identifier("Id")} IN {Sql.In(ids)}";
        var code = "c3";
        var both = (await Db.SqlQueryAsync<int>($"SELECT {Sql.Identifier("Id")} FROM r7_items WHERE {Sql.Identifier("Code")} <> {code} AND {old} AND {listed} ORDER BY 1")).ValueOrThrow();
        Assert.Equal([5], both);
    }

    [SkippableFact]
    public async Task A_duration_stored_as_ticks_has_no_range_limit()
    {
        RequireProvider();
        await FreshAsync<FSpan>();
        FSpan[] rows =
        [
            new() { Id = 1, Length = TimeSpan.FromDays(400) },
            new() { Id = 2, Length = TimeSpan.FromHours(-30) },
            new() { Id = 3, Length = TimeSpan.FromTicks(1) },
        ];
        (await Db.Repository<FSpan>().InsertManyAsync(rows)).ValueOrThrow();
        var read = (await Db.Query<FSpan>().OrderBy(x => x.Length).ToListAsync()).ValueOrThrow();
        Assert.Equal([2, 3, 1], read.Select(x => x.Id));
        Assert.Equal(rows.OrderBy(x => x.Length).Select(x => x.Length), read.Select(x => x.Length));
        var day = TimeSpan.FromDays(1);
        Assert.Equal(1L, (await Db.Query<FSpan>().Where(x => x.Length > day).CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Constraint_errors_name_the_constraint_or_its_columns()
    {
        RequireProvider();
        await DropAsync("f_con");
        await DropAsync("f_con_parent");
        try
        {
            (await Db.ExecuteSqlAsync($"CREATE TABLE f_con_parent (id INT PRIMARY KEY)")).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"CREATE TABLE f_con (id INT PRIMARY KEY, email VARCHAR(50) NOT NULL, parent_id INT NULL, CONSTRAINT uq_f_con_email UNIQUE (email), CONSTRAINT fk_f_con_parent FOREIGN KEY (parent_id) REFERENCES f_con_parent (id))")).ValueOrThrow();
            var secret = "secret@example.com";
            (await Db.ExecuteSqlAsync($"INSERT INTO f_con (id, email) VALUES (1, {secret})")).ValueOrThrow();
            var sqlite = Db.Provider.Name == "sqlite";

            var duplicate = await Db.ExecuteSqlAsync($"INSERT INTO f_con (id, email) VALUES (2, {secret})");
            Assert.Equal(DataErrors.DuplicateKeyCode, duplicate.Error?.Code);
            var unique = DataErrors.ConstraintOf(duplicate.Error);
            Assert.NotNull(unique);
            if (sqlite) Assert.Equal(("f_con", "email"), (unique.Table, Assert.Single(unique.Columns)));
            else Assert.Equal("uq_f_con_email", unique.Name);
            // The value that collided is not part of the error.
            Assert.DoesNotContain("secret", duplicate.Error!.Details);

            var orphan = await Db.ExecuteSqlAsync($"INSERT INTO f_con (id, email, parent_id) VALUES (3, 'b', 77)");
            Assert.Equal(DataErrors.ForeignKeyViolationCode, orphan.Error?.Code);
            if (sqlite) Assert.Null(DataErrors.ConstraintOf(orphan.Error));   // SQLite does not say which key
            else Assert.Equal("fk_f_con_parent", DataErrors.ConstraintOf(orphan.Error)?.Name);

            var missing = await Db.ExecuteSqlAsync($"INSERT INTO f_con (id, email) VALUES (4, NULL)");
            Assert.Equal(DataErrors.ConstraintViolationCode, missing.Error?.Code);
            Assert.Equal("email", Assert.Single(DataErrors.ConstraintOf(missing.Error)!.Columns));

            // A wrapped error still gives its constraint; an unrelated one gives none.
            Assert.NotNull(DataErrors.ConstraintOf(DataErrors.TransactionAborted(duplicate.Error!)));
            Assert.Null(DataErrors.ConstraintOf(DataErrors.Validation("no")));
        }
        finally
        {
            await DropAsync("f_con");
            await DropAsync("f_con_parent");
        }
    }

    [SkippableFact]
    public async Task Cursor_paging_goes_backwards()
    {
        RequireProvider();
        await SeedItemsAsync(7);
        var query = Db.Query<R7Item>().OrderByDescending(x => x.Score).ThenBy(x => x.Code);
        var all = (await query.ToListAsync()).ValueOrThrow().Select(x => x.Id).ToList();

        // Forwards, three pages.
        List<CursorPage<R7Item>> pages = [];
        string? after = null;
        do
        {
            var page = (await query.ToCursorPageAsync(3, after)).ValueOrThrow();
            pages.Add(page);
            after = page.NextCursor;
        } while (after is not null);
        Assert.Equal(all, pages.SelectMany(p => p.Items).Select(x => x.Id));
        Assert.Equal(3, pages.Count);
        Assert.False(pages[0].HasPrevious);
        Assert.True(pages[1].HasPrevious);

        // And back again from the last page: the same pages, in the same order within each.
        var back2 = (await query.ToCursorPageBeforeAsync(3, pages[2].PreviousCursor!)).ValueOrThrow();
        Assert.Equal(pages[1].Items.Select(x => x.Id), back2.Items.Select(x => x.Id));
        Assert.True(back2.HasMore);
        var back1 = (await query.ToCursorPageBeforeAsync(3, back2.PreviousCursor!)).ValueOrThrow();
        Assert.Equal(pages[0].Items.Select(x => x.Id), back1.Items.Select(x => x.Id));
        Assert.False(back1.HasPrevious);
        // Forward from a page reached backwards continues where it should.
        var again = (await query.ToCursorPageAsync(3, back1.NextCursor)).ValueOrThrow();
        Assert.Equal(pages[1].Items.Select(x => x.Id), again.Items.Select(x => x.Id));
        // In front of the first row there is nothing.
        var first = (await query.ToCursorPageAsync(1)).ValueOrThrow();
        var nothing = (await query.ToCursorPageBeforeAsync(3, (await query.ToCursorPageAsync(1, first.NextCursor)).ValueOrThrow().PreviousCursor!)).ValueOrThrow();
        Assert.Equal([all[0]], nothing.Items.Select(x => x.Id));
        Assert.False(nothing.HasPrevious);
    }

    [SkippableFact]
    public async Task Signed_cursors_refuse_anything_the_application_did_not_issue()
    {
        RequireProvider();
        await FreshAsync<R7Tenant>();
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var signed = Fixture.CreateDatabase(new DatabaseOptions { CursorSigningKey = key });
        await using var lifetime = signed;
        var one = signed.ForTenant(1);
        var two = signed.ForTenant(2);
        (await one.Repository<R7Tenant>().InsertManyAsync(Enumerable.Range(1, 5).Select(i => new R7Tenant { Id = i }).ToList())).ValueOrThrow();
        (await two.Repository<R7Tenant>().InsertManyAsync(Enumerable.Range(11, 5).Select(i => new R7Tenant { Id = i }).ToList())).ValueOrThrow();

        var page = (await one.Query<R7Tenant>().OrderBy(x => x.Id).ToCursorPageAsync(2)).ValueOrThrow();
        var cursor = page.NextCursor!;
        Assert.Contains('.', cursor);
        Assert.Equal([3L, 4L], (await one.Query<R7Tenant>().OrderBy(x => x.Id).ToCursorPageAsync(2, cursor)).ValueOrThrow().Items.Select(x => x.Id));

        // Edited, unsigned, signed with another key, or issued to another tenant: all refused.
        var unsigned = (await Db.ForTenant(1).Query<R7Tenant>().OrderBy(x => x.Id).ToCursorPageAsync(2)).ValueOrThrow().NextCursor!;
        var tampered = (cursor[0] == 'A' ? 'B' : 'A') + cursor[1..];
        var otherKey = Fixture.CreateDatabase(new DatabaseOptions { CursorSigningKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32) });
        await using var otherLifetime = otherKey;
        var foreign = (await otherKey.ForTenant(1).Query<R7Tenant>().OrderBy(x => x.Id).ToCursorPageAsync(2)).ValueOrThrow().NextCursor!;
        foreach (var bad in new[] { unsigned, tampered, foreign, cursor + "x", "" })
            Assert.Equal(DataErrors.InvalidCursorCode, (await one.Query<R7Tenant>().OrderBy(x => x.Id).ToCursorPageAsync(2, bad)).Error?.Code);
        Assert.Equal(DataErrors.InvalidCursorCode, (await two.Query<R7Tenant>().OrderBy(x => x.Id).ToCursorPageAsync(2, cursor)).Error?.Code);
        // A database without a key still reads a signed cursor (turning signing off does not break clients).
        Assert.Equal([3L, 4L], (await Db.ForTenant(1).Query<R7Tenant>().OrderBy(x => x.Id).ToCursorPageAsync(2, cursor)).ValueOrThrow().Items.Select(x => x.Id));
    }

    [SkippableFact]
    public async Task With_statement_savepoints_a_failed_statement_leaves_the_transaction_usable_everywhere()
    {
        RequireProvider();
        await SeedItemsAsync();
        var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
        await using var lifetime = tx;
        tx.StatementSavepoints = true;
        (await tx.Db.Repository<R7Item>().InsertAsync(new R7Item { Id = 10, Code = "x" })).ValueOrThrow();
        Assert.Equal(DataErrors.DuplicateKeyCode, (await tx.Db.Repository<R7Item>().InsertAsync(new R7Item { Id = 1, Code = "dup" })).Error?.Code);
        Assert.False(tx.IsAborted);
        Assert.Equal(4L, (await tx.Db.Query<R7Item>().CountAsync()).ValueOrThrow());
        Assert.True((await tx.Db.ExecuteSqlAsync($"SELECT * FROM no_such_table_f")).IsFailure);
        (await tx.Db.Repository<R7Item>().InsertAsync(new R7Item { Id = 11, Code = "y" })).ValueOrThrow();
        (await tx.CommitAsync()).ThrowIfFailure();
        Assert.Equal(5L, (await Db.Query<R7Item>().CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task A_Contains_list_longer_than_the_parameter_limit_goes_as_one_parameter()
    {
        RequireProvider();
        await SeedItemsAsync(6);
        // 70 000 values: more than any provider's parameter limit (2 100 to 65 535).
        var ids = Enumerable.Range(3, 70_000).ToList();
        var found = (await Db.Query<R7Item>().Where(x => ids.Contains(x.Id)).OrderBy(x => x.Id).Select(x => x.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal([3, 4, 5, 6], found);
        var others = (await Db.Query<R7Item>().Where(x => !ids.Contains(x.Id)).OrderBy(x => x.Id).Select(x => x.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal([1, 2], others);

        // A null in the list still finds the rows without a value (Score is null for even ids).
        var scores = Enumerable.Range(3, 70_000).Select(i => (int?)i).Append(null).ToList();
        var scored = (await Db.Query<R7Item>().Where(x => scores.Contains(x.Score)).OrderBy(x => x.Id).Select(x => x.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal([2, 3, 4, 5, 6], scored);

        // The same query with another list of the same length reuses the cached shape and binds the new values.
        var shifted = Enumerable.Range(1, 70_000).Select(i => i == 1 ? 1 : i + 10).ToList();
        Assert.Equal([1], (await Db.Query<R7Item>().Where(x => shifted.Contains(x.Id)).Select(x => x.Id).ToListAsync()).ValueOrThrow());

        // It works in set-based writes as well.
        Assert.Equal(4, (await Db.Query<R7Item>().Where(x => ids.Contains(x.Id)).UpdateAsync(x => new R7Item { Age = 0 })).ValueOrThrow());

        // Strings: one parameter where the database reads them back in the column's own collation, separate parameters elsewhere.
        var codes = Enumerable.Range(5, 40_000).Select(i => "c" + i).ToList();
        var byCode = await Db.Query<R7Item>().Where(x => codes.Contains(x.Code)).OrderBy(x => x.Id).Select(x => x.Id).ToListAsync();
        if (Db.Provider.Dialect.PackedList(PackedListKind.Text, false) is null && codes.Count > Db.Provider.Capabilities.ParameterLimit)
            Assert.Equal(DataErrors.ParameterLimitCode, byCode.Error?.Code);
        else
            Assert.Equal([5, 6], byCode.ValueOrThrow());
    }

    private CL.Data.Configuration.DataConnectionConfig ConfigWith(Action<CL.Data.Configuration.DataConnectionConfig> change)
    {
        // A copy of the suite's own connection settings, whichever of them the provider uses.
        var config = new CL.Data.Configuration.DataConnectionConfig();
        foreach (var property in typeof(CL.Data.Configuration.DataConnectionConfig).GetProperties().Where(p => p is { CanRead: true, CanWrite: true }))
            property.SetValue(config, property.GetValue(Db.Config));
        change(config);
        return config;
    }

    [SkippableFact]
    public async Task A_retry_budget_stops_retrying_a_unit_of_work_once_it_is_spent()
    {
        RequireProvider();
        await using var unlimited = Database.Create("budget-off", Fixture.Provider, ConfigWith(c => c.RetryBaseDelayMs = 20)).ValueOrThrow();
        var attempts = 0;
        var failed = await unlimited.InTransactionAsync((_, _) =>
        {
            attempts++;
            return ValueTask.FromResult<Result>(DataErrors.Deadlock("always"));
        }, maxAttempts: 4);
        Assert.Equal(DataErrors.DeadlockCode, failed.Error?.Code);
        Assert.Equal(4, attempts);

        // 20 ms base delay (10 ms at least, with jitter), 5 ms budget: the first wait alone would overrun it.
        await using var budgeted = Database.Create("budget-on", Fixture.Provider, ConfigWith(c => { c.RetryBaseDelayMs = 20; c.RetryBudgetMs = 5; })).ValueOrThrow();
        attempts = 0;
        failed = await budgeted.InTransactionAsync((_, _) =>
        {
            attempts++;
            return ValueTask.FromResult<Result>(DataErrors.Deadlock("always"));
        }, maxAttempts: 4);
        Assert.Equal(DataErrors.DeadlockCode, failed.Error?.Code);
        Assert.Equal(1, attempts);
    }

    [SkippableFact]
    public async Task A_full_connection_pool_has_its_own_error_code()
    {
        RequireProvider();
        Skip.If(Fixture.Provider.Name.Contains("sqlite", StringComparison.OrdinalIgnoreCase), "SQLite connections are not limited by a pool size.");
        await SeedItemsAsync();
        await using var small = Database.Create("pool-of-one", Fixture.Provider,
            ConfigWith(c => { c.MinPoolSize = 0; c.MaxPoolSize = 1; c.ConnectTimeoutSeconds = 1; })).ValueOrThrow();
        var tx = (await small.BeginTransactionAsync()).ValueOrThrow();   // holds the only connection
        await using (tx)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var blocked = await small.Query<R7Item>().CountAsync();
            Assert.Equal(DataErrors.PoolExhaustedCode, blocked.Error?.Code);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3.5), $"not retried: {watch.Elapsed}");   // one connect timeout, no retries
            Assert.Equal(3L, (await tx.Db.Query<R7Item>().CountAsync()).ValueOrThrow());
        }
        Assert.Equal(3L, (await small.Query<R7Item>().CountAsync()).ValueOrThrow());   // free again
    }

    private bool IsMySql => Fixture.Provider.Name.Contains("mysql", StringComparison.OrdinalIgnoreCase);

    [SkippableFact]
    public async Task A_partial_index_is_created_once_and_enforced()
    {
        RequireProvider();
        await DropAsync("f_partial");
        var synced = await Db.Schema.SyncAsync<FPartial>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true });
        if (IsMySql)
        {
            Assert.Equal(DataErrors.UnsupportedCode, synced.Error?.Code);   // MySQL has no partial indexes
            return;
        }
        synced.ValueOrThrow();
        var rows = Db.Repository<FPartial>();
        (await rows.InsertManyAsync([
            new FPartial { Id = 1, Code = "a", State = 0 }, new FPartial { Id = 2, Code = "a", State = 0 }, new FPartial { Id = 3, Code = "a", State = 1 },
        ])).ValueOrThrow();
        Assert.Equal(DataErrors.DuplicateKeyCode, (await rows.InsertAsync(new FPartial { Id = 4, Code = "a", State = 1 })).Error?.Code);

        // The index is recognised by its name from now on: nothing to create, nothing to drop, at any level.
        var plan = (await Db.Schema.PlanAsync<FPartial>(SchemaSyncLevel.Full)).ValueOrThrow();
        Assert.True(plan.IsEmpty, string.Join("; ", plan.Apply.Concat(plan.Pending)));
        Assert.Empty(plan.UnmanagedIndexes);
        (await Db.Schema.SyncAsync<FPartial>(new SchemaSyncOptions { Level = SchemaSyncLevel.Full, Force = true })).ValueOrThrow();
        Assert.Equal(DataErrors.DuplicateKeyCode, (await rows.InsertAsync(new FPartial { Id = 4, Code = "a", State = 1 })).Error?.Code);
    }

    [SkippableFact]
    public async Task A_full_text_index_is_created_where_table_sync_can()
    {
        RequireProvider();
        await DropAsync("f_text");
        var synced = await Db.Schema.SyncAsync<FText>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true });
        if (!IsMySql)
        {
            Assert.Equal(DataErrors.UnsupportedCode, synced.Error?.Code);
            return;
        }
        synced.ValueOrThrow();
        (await Db.Repository<FText>().InsertManyAsync([
            new FText { Id = 1, Body = "the quick brown fox" }, new FText { Id = 2, Body = "a lazy dog sleeps" }, new FText { Id = 3, Body = "nothing here" },
        ])).ValueOrThrow();
        var found = (await Db.Query<FText>().Where(x => SqlFn.FullText.Match(x.Body, "fox")).Select(x => x.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal([1], found);
        var plan = (await Db.Schema.PlanAsync<FText>(SchemaSyncLevel.Full)).ValueOrThrow();
        Assert.True(plan.IsEmpty, string.Join("; ", plan.Apply.Concat(plan.Pending)));
    }

    [SkippableFact]
    public async Task A_plan_lists_the_indexes_table_sync_leaves_alone()
    {
        RequireProvider();
        await SeedItemsAsync();
        var names = Map<R7Item>().GetNames(Db.NamingPolicy);
        var age = Sql.Identifier(names.Of(Map<R7Item>().Columns.Single(c => c.PropertyName == nameof(R7Item.Age))));
        var code = Sql.Identifier(names.Of(Map<R7Item>().Columns.Single(c => c.PropertyName == nameof(R7Item.Code))));
        if (IsMySql) (await Db.ExecuteSqlAsync($"CREATE INDEX ix_r7_handmade ON {Sql.Identifier(names.Table)} ({code}(3))")).ValueOrThrow();
        else (await Db.ExecuteSqlAsync($"CREATE INDEX ix_r7_handmade ON {Sql.Identifier(names.Table)} ({age}) WHERE {age} > 5")).ValueOrThrow();

        var plan = (await Db.Schema.PlanAsync<R7Item>(SchemaSyncLevel.Full)).ValueOrThrow();
        var unmanaged = Assert.Single(plan.UnmanagedIndexes);
        Assert.Equal("ix_r7_handmade", unmanaged.Name);
        Assert.Equal(IsMySql ? "prefix" : "partial", unmanaged.Kind);
        Assert.DoesNotContain(plan.Apply.Concat(plan.Pending), c => c is DropIndexChange);

        (await Db.Schema.SyncAsync<R7Item>(new SchemaSyncOptions { Level = SchemaSyncLevel.Full, Force = true })).ValueOrThrow();
        Assert.Single((await Db.Schema.PlanAsync<R7Item>(SchemaSyncLevel.Full)).ValueOrThrow().UnmanagedIndexes);   // still there
    }

    [SkippableFact]
    public async Task A_password_provider_supplies_and_rotates_the_password()
    {
        RequireProvider();
        var kind = Fixture.Provider.Name.ToLowerInvariant();
        if (kind.Contains("sqlite"))
        {
            var refused = Database.Create("no-password", Fixture.Provider, ConfigWith(_ => { }),
                new DatabaseOptions { PasswordProvider = _ => ValueTask.FromResult("x") });
            Assert.Equal(DataErrors.UnsupportedCode, refused.Error?.Code);
            return;
        }

        var user = "cl_rot_" + Guid.NewGuid().ToString("N")[..8];
        const string one = "Rot_one_1!x", two = "Rot_two_2!x";
        string[] create = kind switch
        {
            var k when k.Contains("mysql") => [$"CREATE USER '{user}'@'%' IDENTIFIED BY '{one}'", $"GRANT ALL ON *.* TO '{user}'@'%'"],
            var k when k.Contains("postgres") => [$"CREATE ROLE {user} LOGIN PASSWORD '{one}'"],
            _ => [$"CREATE LOGIN {user} WITH PASSWORD = '{one}', CHECK_POLICY = OFF", $"CREATE USER {user} FOR LOGIN {user}"],
        };
        var rotate = kind switch
        {
            var k when k.Contains("mysql") => $"ALTER USER '{user}'@'%' IDENTIFIED BY '{two}'",
            var k when k.Contains("postgres") => $"ALTER ROLE {user} PASSWORD '{two}'",
            _ => $"ALTER LOGIN {user} WITH PASSWORD = '{two}'",
        };
        string[] drop = kind switch
        {
            var k when k.Contains("mysql") => [$"DROP USER IF EXISTS '{user}'@'%'"],
            var k when k.Contains("postgres") => [$"DROP ROLE IF EXISTS {user}"],
            _ => [$"DROP USER IF EXISTS {user}", $"DROP LOGIN {user}"],
        };
        foreach (var statement in create) (await Db.ExecuteSqlAsync(SqlText.Raw(statement))).ValueOrThrow();
        try
        {
            var secret = one;
            var asked = 0;
            var options = new DatabaseOptions
            {
                PasswordProvider = _ => { asked++; return ValueTask.FromResult(secret); },
                PasswordRefreshInterval = TimeSpan.FromHours(1),
            };
            // The configured password is wrong: only the provider's can sign in.
            await using (var db = Database.Create("rotating", Fixture.Provider, ConfigWith(c => { c.Username = user; c.Password = "not-the-password"; c.MinPoolSize = 0; }), options).ValueOrThrow())
            {
                Assert.Equal(1, (await db.SqlScalarAsync<int>($"SELECT 1")).ValueOrThrow());
                Assert.Equal(1, (await db.SqlScalarAsync<int>($"SELECT 1")).ValueOrThrow());
                Assert.Equal(1, asked);   // cached for the refresh interval

                // Rotated on the server long before the refresh is due. An open session keeps working; the next new
                // session is refused with the old password, which makes the provider be asked again.
                var tx = (await db.BeginTransactionAsync()).ValueOrThrow();
                await using (tx)
                {
                    (await Db.ExecuteSqlAsync(SqlText.Raw(rotate))).ValueOrThrow();
                    secret = two;
                    Assert.Equal(1, (await tx.Db.SqlScalarAsync<int>($"SELECT 1")).ValueOrThrow());
                    Assert.Equal(1, (await db.SqlScalarAsync<int>($"SELECT 1")).ValueOrThrow());
                    Assert.Equal(2, asked);
                }
                Assert.Equal(1, (await db.SqlScalarAsync<int>($"SELECT 1")).ValueOrThrow());
            }

            // A provider that fails before there is any password is an ordinary failed result.
            await using var broken = Database.Create("no-secret", Fixture.Provider, ConfigWith(c => { c.Username = user; c.RetryCount = 0; }),
                new DatabaseOptions { PasswordProvider = _ => throw new InvalidOperationException("vault is down") }).ValueOrThrow();
            Assert.True((await broken.SqlScalarAsync<int>($"SELECT 1")).IsFailure);
        }
        finally
        {
            foreach (var statement in drop) await Db.ExecuteSqlAsync(SqlText.Raw(statement));
        }
    }

    private sealed class ServedBy : CL.Data.Pipeline.IDataInterceptor
    {
        public string? Last { get; private set; }

        public ValueTask OnExecutedAsync(CL.Data.Pipeline.CommandContext context, Error? error)
        {
            if (!context.IsWrite && !context.InTransaction) Last = context.Node?.Name ?? "primary";
            return ValueTask.CompletedTask;
        }
    }

    [SkippableFact]
    public async Task Reads_after_a_write_token_use_a_replica_only_once_it_has_caught_up()
    {
        RequireProvider();
        await SeedItemsAsync();
        var kind = Fixture.Provider.Name.ToLowerInvariant();
        Skip.If(kind.Contains("sqlite"), "SQLite has no replicas.");
        var served = new ServedBy();
        // The server doubles as its own replica: the only replication a single test server has.
        await using var db = Database.Create("positions", Fixture.Provider, ConfigWith(c =>
        {
            c.ReadPreference = CL.Data.Routing.ReadPreference.PreferReplica;
            c.StickyAfterWriteMs = 0;
            c.Replicas = [new CL.Data.Configuration.ReplicaConfig { Name = "self", ConnectionString = Db.Config.ConnectionString }];
        }), new DatabaseOptions { Interceptors = [served] }).ValueOrThrow();

        (await db.Query<R7Item>().Where(x => x.Id == 1).UpdateAsync(x => new R7Item { Age = 77 })).ValueOrThrow();
        var token = await db.GetWriteTokenAsync();
        if (token.IsFailure)
        {
            // SQL Server (no readable position) and MySQL without GTIDs say so instead of handing out a token that proves nothing.
            Assert.Equal(DataErrors.UnsupportedCode, token.Error!.Code);
            Assert.DoesNotContain("postgres", kind);
            return;
        }

        Assert.Equal(77, (await db.ReadAfter(token.Value).Query<R7Item>().Where(x => x.Id == 1).Select(x => x.Age).ToListAsync()).ValueOrThrow().Single());
        Assert.Equal("self", served.Last);   // caught up: the replica serves it

        // A token no replica can confirm (here: not a position at all) keeps the read on the primary.
        var unknown = new CL.Data.Routing.WriteToken("not-a-position");
        Assert.Equal(77, (await db.ReadAfter(unknown).Query<R7Item>().Where(x => x.Id == 1).Select(x => x.Age).ToListAsync()).ValueOrThrow().Single());
        Assert.Equal("primary", served.Last);
        var only = await db.ReadAfter(unknown).ReadFrom(CL.Data.Routing.ReadPreference.ReplicaOnly).Query<R7Item>().CountAsync();
        Assert.Equal(DataErrors.NoHealthyNodeCode, only.Error?.Code);

        Assert.Equal(DataErrors.ValidationCode, (await db.InTransactionAsync(async (tx, ct) =>
            (await tx.Db.GetWriteTokenAsync(ct)).IsFailure ? DataErrors.Validation("in a transaction") : Result.Success())).Error?.Code);
    }

    [SkippableFact]
    public async Task Bit_masks_flags_and_more_string_methods_translate()
    {
        RequireProvider();
        await FreshAsync<FMember>();
        (await Db.Repository<FMember>().InsertManyAsync([
            new FMember { Id = 1, Name = "  ann", Permissions = FPermission.Read, Bits = 0b0101 },
            new FMember { Id = 2, Name = "bob  ", Permissions = FPermission.Read | FPermission.Write, Bits = 0b0010 },
            new FMember { Id = 3, Name = "cy-rus", Permissions = FPermission.Read | FPermission.Write | FPermission.Admin, Bits = 0b1000 },
        ])).ValueOrThrow();

        async Task<List<int>> IdsAsync(System.Linq.Expressions.Expression<Func<FMember, bool>> where) =>
            (await Db.Query<FMember>().Where(where).OrderBy(x => x.Id).Select(x => x.Id).ToListAsync()).ValueOrThrow();

        var mask = 0b0100;
        Assert.Equal([1], await IdsAsync(x => (x.Bits & mask) != 0));
        Assert.Equal([1, 2], await IdsAsync(x => (x.Bits & 8) == 0));
        Assert.Equal([2, 3], await IdsAsync(x => (x.Bits | 1) != 5));
        Assert.Equal([2, 3], await IdsAsync(x => (x.Permissions & FPermission.Write) != 0));
        Assert.Equal([3], await IdsAsync(x => x.Permissions.HasFlag(FPermission.Admin)));
        var both = FPermission.Read | FPermission.Write;
        Assert.Equal([2, 3], await IdsAsync(x => x.Permissions.HasFlag(both)));
        Assert.Equal([1], await IdsAsync(x => !x.Permissions.HasFlag(FPermission.Write)));
        // Mixed with comparisons and other operators: the brackets keep the meaning on every database.
        Assert.Equal([1, 3], await IdsAsync(x => (x.Bits & 4) == 4 || x.Id + (x.Bits & 8) == 11));

        Assert.Equal([1], await IdsAsync(x => x.Name.TrimStart() == "ann"));
        Assert.Equal([2], await IdsAsync(x => x.Name.TrimEnd() == "bob"));
        Assert.Equal([3], await IdsAsync(x => x.Name.IndexOf("-") == 2));
        Assert.Equal([1, 2], await IdsAsync(x => x.Name.IndexOf("-") < 0));
        var positions = (await Db.Query<FMember>().OrderBy(x => x.Id).Select(x => x.Name.IndexOf("b")).ToListAsync()).ValueOrThrow();
        Assert.Equal([-1, 0, -1], positions);
    }

    [SkippableFact]
    public async Task An_include_can_filter_and_order_the_children()
    {
        RequireProvider();
        await Fixture.ResetAsync();
        (await Db.Repository<Product>().InsertManyAsync([
            new Product { Sku = "INC-1", Name = "one", Price = 1m, Stock = 1 }, new Product { Sku = "INC-2", Name = "two", Price = 1m, Stock = 1 },
        ])).ValueOrThrow();
        var ids = (await Db.Query<Product>().Where(p => p.Sku.StartsWith("INC-")).OrderBy(p => p.Sku).Select(p => p.Id).ToListAsync()).ValueOrThrow();
        var (first, second) = (ids[0], ids[1]);
        (await Db.Repository<ProductTag>().InsertManyAsync([
            new ProductTag { ProductId = first, Tag = "a", Weight = 1 }, new ProductTag { ProductId = first, Tag = "b", Weight = 9 },
            new ProductTag { ProductId = first, Tag = "c", Weight = 5 }, new ProductTag { ProductId = second, Tag = "d", Weight = 2 },
        ])).ValueOrThrow();

        var tags = new CollectionRelationship<Product, ProductTag, long>(p => p.Id, t => t.ProductId, (p, list) => p.Tags = list);
        var heavy = tags.Where(t => t.Weight >= 5).OrderByDescending(t => t.Weight);
        var loaded = (await Db.Query<Product>().Where(p => p.Sku.StartsWith("INC-")).OrderBy(p => p.Id).Include(heavy).ToListAsync()).ValueOrThrow();
        Assert.Equal(["b", "c"], loaded[0].Tags.Select(t => t.Tag));   // filtered, heaviest first
        Assert.Empty(loaded[1].Tags);                                  // a parent without such children

        // The declared relationship itself is unchanged.
        var all = (await Db.Query<Product>().Where(p => p.Sku.StartsWith("INC-")).OrderBy(p => p.Id).Include(tags.OrderBy(t => t.Tag)).ToListAsync()).ValueOrThrow();
        Assert.Equal(["a", "b", "c"], all[0].Tags.Select(t => t.Tag));
        Assert.Equal(["d"], all[1].Tags.Select(t => t.Tag));
    }
}
