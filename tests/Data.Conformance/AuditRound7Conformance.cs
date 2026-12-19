using System.Linq.Expressions;
using CL.Data;
using CL.Data.Errors;
using CL.Data.Query;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>A row with numbers of several kinds.</summary>
[Table(Name = "r7_items")]
public sealed class R7Item
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>A short text.</summary>
    [Column(Size = 20)] public string Code { get; set; } = "";
    /// <summary>A 32-bit number.</summary>
    public int Age { get; set; }
    /// <summary>A number or null.</summary>
    public int? Score { get; set; }
    /// <summary>A decimal.</summary>
    [Column(Precision = 18, Scale = 4)] public decimal Balance { get; set; }
    /// <summary>A floating-point number.</summary>
    public double Ratio { get; set; }
    /// <summary>A flag.</summary>
    public bool Admin { get; set; }
    /// <summary>Text or null.</summary>
    [Column(Size = 50)] public string? Bio { get; set; }
}

/// <summary>A row guarded by a binary concurrency token.</summary>
[Table(Name = "r7_tokens")]
public sealed class R7Token
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>A text.</summary>
    [Column(Size = 50)] public string Name { get; set; } = "";
    /// <summary>The token.</summary>
    [ConcurrencyToken] public byte[]? Version { get; set; }
}

/// <summary>A tenant-owned counter.</summary>
[Table(Name = "r7_tenant")]
public sealed class R7Tenant
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public long Id { get; set; }
    /// <summary>Tenant.</summary>
    [TenantKey] public int TenantId { get; set; }
    /// <summary>A counter.</summary>
    public int Hits { get; set; }
}

/// <summary>A table that gets indexes the model cannot describe.</summary>
[Table(Name = "r7_indexed")]
public sealed class R7Indexed
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>A title.</summary>
    [Column(Size = 100)] public string Title { get; set; } = "";
    /// <summary>An address.</summary>
    [Column(Size = 100)] public string Email { get; set; } = "";
}

/// <summary>A 64-bit unsigned value.</summary>
[Table(Name = "r7_big")]
public sealed class R7Big
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>The value.</summary>
    public ulong Large { get; set; }
}

/// <summary>Regression tests for the seventh audit: defects found by running real scenarios against each database.</summary>
public abstract class AuditRound7Conformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private static CL.Data.Mapping.EntityMap Map<T>() => CL.Data.Mapping.EntityAccessorRegistry.Get<T>().ValueOrThrow().Map;

    private async Task DropAsync(string table) =>
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier(table)}")).ValueOrThrow();

    private async Task FreshAsync<T>()
    {
        await DropAsync(Map<T>().GetNames(Db.NamingPolicy).Table);
        (await Db.Schema.SyncAsync<T>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
    }

    private async Task SeedItemsAsync()
    {
        await FreshAsync<R7Item>();
        (await Db.Repository<R7Item>().InsertManyAsync(
        [
            new() { Id = 1, Code = "a", Age = 2_000_000_000, Score = 1, Balance = 10.5m, Ratio = 2.5 },
            new() { Id = 2, Code = "b", Age = 2_000_000_000, Score = null, Balance = 7m, Ratio = 2.5 },
            new() { Id = 3, Code = "c", Age = 3, Score = 3, Balance = 0.25m, Ratio = 2.5 },
        ])).ValueOrThrow();
    }

    // ── Transactions ────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task A_failed_statement_is_not_committed_as_if_it_had_worked()
    {
        RequireProvider();
        await SeedItemsAsync();
        var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
        await using var lifetime = tx;
        (await tx.Db.Repository<R7Item>().InsertAsync(new R7Item { Id = 10, Code = "x" })).ValueOrThrow();
        var duplicate = await tx.Db.Repository<R7Item>().InsertAsync(new R7Item { Id = 1, Code = "dup" });
        Assert.Equal(DataErrors.DuplicateKeyCode, duplicate.Error?.Code);

        if (Db.Provider.Capabilities.ErrorAbortsTransaction)
        {
            // PostgreSQL has discarded the transaction: COMMIT would answer ROLLBACK and report success.
            Assert.True(tx.IsAborted);
            var next = await tx.Db.Query<R7Item>().CountAsync();
            Assert.Equal(DataErrors.TransactionAbortedCode, next.Error?.Code);
            Assert.Equal(DataErrors.DuplicateKeyCode, next.Error?.InnerError?.Code);
            Assert.Equal(DataErrors.TransactionAbortedCode, (await tx.CommitAsync()).Error?.Code);
            Assert.Null((await Db.Repository<R7Item>().GetByIdAsync(10)).ValueOrThrow());
        }
        else
        {
            Assert.False(tx.IsAborted);
            (await tx.CommitAsync()).ThrowIfFailure();
            Assert.NotNull((await Db.Repository<R7Item>().GetByIdAsync(10)).ValueOrThrow());
        }
    }

    [SkippableFact]
    public async Task Rolling_back_to_a_savepoint_revives_the_transaction()
    {
        RequireProvider();
        await SeedItemsAsync();
        var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
        await using var lifetime = tx;
        (await tx.Db.Repository<R7Item>().InsertAsync(new R7Item { Id = 10, Code = "x" })).ValueOrThrow();
        (await tx.SavepointAsync("before")).ThrowIfFailure();
        Assert.True((await tx.Db.Repository<R7Item>().InsertAsync(new R7Item { Id = 1, Code = "dup" })).IsFailure);
        (await tx.RollbackToSavepointAsync("before")).ThrowIfFailure();
        Assert.False(tx.IsAborted);
        (await tx.CommitAsync()).ThrowIfFailure();
        Assert.NotNull((await Db.Repository<R7Item>().GetByIdAsync(10)).ValueOrThrow());
    }

    // ── Queries ─────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task A_captured_value_in_a_group_key_groups_the_rows()
    {
        RequireProvider();
        await SeedItemsAsync();
        var limit = 15;
        var groups = (await Db.Query<R7Item>().GroupBy(x => x.Age > limit).Select(g => new { g.Key, N = g.Count() }).ToListAsync()).ValueOrThrow();
        Assert.Equal([(false, 1), (true, 2)], groups.OrderBy(g => g.Key).Select(g => (g.Key, g.N)));
        var none = "none";
        var byBio = (await Db.Query<R7Item>().GroupBy(x => x.Bio ?? none).Select(g => new { g.Key, N = g.Count() }).ToListAsync()).ValueOrThrow();
        Assert.Equal(("none", 3), (Assert.Single(byBio).Key, byBio[0].N));
        var having = (await Db.Query<R7Item>().GroupBy(x => x.Age > limit).Having(g => g.Count() > 1).OrderBy(g => g.Key)
            .Select(g => new { g.Key, N = g.Count() }).ToListAsync()).ValueOrThrow();
        Assert.True(Assert.Single(having).Key);
        var suffix = "-x";
        var distinct = (await Db.Query<R7Item>().Select(x => x.Code + suffix).Distinct().ToListAsync()).ValueOrThrow();
        Assert.Equal(["a-x", "b-x", "c-x"], distinct.Order());
    }

    [SkippableFact]
    public async Task Where_not_in_ignores_null_keys_of_the_subquery()
    {
        RequireProvider();
        await SeedItemsAsync();
        // Two ages are not among the scores; the NULL score must not turn NOT IN into "unknown" for every row.
        Assert.Equal(2L, (await Db.Query<R7Item>().WhereNotIn<R7Item, int?>(x => x.Age, inner => inner.Score).CountAsync()).ValueOrThrow());
        Assert.Equal(1L, (await Db.Query<R7Item>().WhereNotIn<R7Item, int?>(x => x.Id, inner => inner.Score).CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Boolean_expressions_are_values_in_set_and_order_by()
    {
        RequireProvider();
        await SeedItemsAsync();
        Assert.Equal(1, (await Db.Query<R7Item>().Where(x => x.Id == 3).UpdateAsync(x => new R7Item { Admin = !x.Admin })).ValueOrThrow());
        Assert.True((await Db.Repository<R7Item>().GetByIdAsync(3)).ValueOrThrow()!.Admin);
        Assert.Equal(3, (await Db.Query<R7Item>().AllRows().UpdateAsync(x => new R7Item { Admin = x.Age > 100 })).ValueOrThrow());
        Assert.Equal([3, 1, 2], (await Db.Query<R7Item>().OrderBy(x => x.Admin).ThenBy(x => x.Id).Select(x => x.Id).ToListAsync()).ValueOrThrow());
        Assert.Equal([1, 3, 2], (await Db.Query<R7Item>().OrderBy(x => x.Score == null).ThenBy(x => x.Id).Select(x => x.Id).ToListAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Arithmetic_follows_dotnet_for_fractions_and_wide_integers()
    {
        RequireProvider();
        await SeedItemsAsync();
        Assert.Equal(2L, (await Db.Query<R7Item>().Where(x => x.Balance % 1 != 0).CountAsync()).ValueOrThrow());
        Assert.Equal(3L, (await Db.Query<R7Item>().Where(x => x.Ratio % 2 == 0.5).CountAsync()).ValueOrThrow());
        Assert.Equal(4_000_000_003L, (await Db.Query<R7Item>().SumAsync(x => (long)x.Age)).ValueOrThrow());
        Assert.Equal(2L, (await Db.Query<R7Item>().Where(x => (long)x.Age * 2 > 3_000_000_000L).CountAsync()).ValueOrThrow());
        var ratio = Assert.Single((await Db.Query<R7Item>().Where(x => x.Id == 3).Select(x => x.Age / 7.0).ToListAsync()).ValueOrThrow());
        Assert.Equal(3 / 7.0, ratio, 12);
    }

    private sealed class Swap(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    private static Expression<Func<R7Item, bool>> Either(Expression<Func<R7Item, bool>> a, Expression<Func<R7Item, bool>> b) =>
        Expression.Lambda<Func<R7Item, bool>>(Expression.OrElse(a.Body, new Swap(b.Parameters[0], a.Parameters[0]).Visit(b.Body)), a.Parameters[0]);

    [SkippableFact]
    public async Task A_plan_cached_for_one_shared_constant_is_not_reused_for_two_values()
    {
        RequireProvider();
        await SeedItemsAsync();
        static Expression<Func<R7Item, bool>> Is(string code) => x => x.Code == code;
        var same = Is("zzz");
        Assert.Equal(0L, (await Db.Query<R7Item>().Where(Either(same, same)).CountAsync()).ValueOrThrow());
        // The same shape, but two different captured values: both must reach the database.
        Assert.Equal(2L, (await Db.Query<R7Item>().Where(Either(Is("a"), Is("b"))).CountAsync()).ValueOrThrow());
    }

    // ── Writes ──────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Counters_cannot_move_a_row_to_another_tenant_or_key()
    {
        RequireProvider();
        await FreshAsync<R7Tenant>();
        var one = Db.ForTenant(1);
        (await one.Repository<R7Tenant>().InsertAsync(new R7Tenant { Id = 1 })).ValueOrThrow();
        Assert.Equal(DataErrors.ValidationCode, (await one.Repository<R7Tenant>().IncrementAsync(1L, x => x.TenantId, 1)).Error?.Code);
        Assert.Equal(DataErrors.ValidationCode, (await one.Repository<R7Tenant>().IncrementAsync(1L, x => x.Id, 100L)).Error?.Code);
        Assert.True((await one.Repository<R7Tenant>().IncrementAsync(1L, x => x.Hits, 2)).ValueOrThrow());
        Assert.Equal(2, (await one.Repository<R7Tenant>().GetByIdAsync(1L)).ValueOrThrow()!.Hits);
        Assert.Null((await Db.ForTenant(2).Repository<R7Tenant>().GetByIdAsync(1L)).ValueOrThrow());
    }

    [SkippableFact]
    public async Task A_large_tenant_upsert_is_checked_without_a_deep_expression()
    {
        RequireProvider();
        await FreshAsync<R7Tenant>();
        var one = Db.ForTenant(1);
        (await one.Repository<R7Tenant>().UpsertManyAsync(Enumerable.Range(1, 1500).Select(i => new R7Tenant { Id = i, Hits = i }).ToList())).ValueOrThrow();
        Assert.Equal(1500L, (await one.Repository<R7Tenant>().CountAsync()).ValueOrThrow());
        // A row of another tenant under one of the keys still stops the whole upsert.
        var other = await Db.ForTenant(2).Repository<R7Tenant>().UpsertManyAsync(Enumerable.Range(1400, 200).Select(i => new R7Tenant { Id = i }).ToList());
        Assert.Equal(DataErrors.ConflictCode, other.Error?.Code);
        Assert.Equal(0L, (await Db.ForTenant(2).Repository<R7Tenant>().CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task A_binary_concurrency_token_stops_a_lost_update()
    {
        RequireProvider();
        await FreshAsync<R7Token>();
        var rows = Db.Repository<R7Token>();
        (await rows.InsertAsync(new R7Token { Id = 1, Name = "a" })).ValueOrThrow();
        var first = (await rows.GetByIdAsync(1)).ValueOrThrow()!;
        var second = (await rows.GetByIdAsync(1)).ValueOrThrow()!;
        Assert.NotNull(first.Version);
        first.Name = "first";
        second.Name = "second";
        (await rows.UpdateAsync(first)).ValueOrThrow();
        Assert.Equal(DataErrors.ConcurrencyCode, (await rows.UpdateAsync(second)).Error?.Code);
        // The winner holds the new token and can write again.
        first.Name = "again";
        (await rows.UpdateAsync(first)).ValueOrThrow();
        Assert.Equal("again", (await rows.GetByIdAsync(1)).ValueOrThrow()!.Name);
    }

    [SkippableFact]
    public async Task A_value_that_does_not_fit_its_column_has_its_own_error()
    {
        RequireProvider();
        if (Db.Provider.Name == "sqlite")
        {
            // SQLite enforces no lengths; its INTEGER cannot hold the upper half of ulong.
            await FreshAsync<R7Big>();
            Assert.Equal(DataErrors.ValueOutOfRangeCode, (await Db.Repository<R7Big>().InsertAsync(new R7Big { Id = 1, Large = ulong.MaxValue })).Error?.Code);
            (await Db.Repository<R7Big>().InsertAsync(new R7Big { Id = 2, Large = long.MaxValue })).ValueOrThrow();
            Assert.Equal((ulong)long.MaxValue, Assert.Single((await Db.Query<R7Big>().ToListAsync()).ValueOrThrow()).Large);
            return;
        }
        await SeedItemsAsync();
        var tooLong = await Db.Repository<R7Item>().InsertAsync(new R7Item { Id = 50, Code = new string('x', 21) });
        Assert.Equal(DataErrors.ValueOutOfRangeCode, tooLong.Error?.Code);
        var overflow = await Db.Query<R7Item>().Where(x => x.Id == 1).UpdateAsync(x => new R7Item { Age = x.Age + x.Age });
        Assert.Equal(DataErrors.ValueOutOfRangeCode, overflow.Error?.Code);
    }

    // ── Schema ──────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Sync_leaves_indexes_the_model_cannot_describe()
    {
        RequireProvider();
        await FreshAsync<R7Indexed>();
        string[] extra = Db.Provider.Name switch
        {
            "mysql" => ["CREATE FULLTEXT INDEX r7_ft ON r7_indexed (Title)", "CREATE INDEX r7_prefix ON r7_indexed (Email(10))"],
            "postgresql" =>
            [
                "CREATE UNIQUE INDEX r7_partial ON r7_indexed (\"Email\") WHERE \"Title\" <> ''",
                "CREATE INDEX r7_gin ON r7_indexed USING gin (to_tsvector('simple', \"Title\"))",
                "CREATE INDEX r7_hash ON r7_indexed USING hash (\"Title\")",
                "ALTER TABLE r7_indexed ADD CONSTRAINT r7_uq UNIQUE (\"Email\")",
            ],
            "sqlserver" =>
            [
                "CREATE UNIQUE INDEX r7_partial ON r7_indexed (Email) WHERE Title <> ''",
                "CREATE NONCLUSTERED COLUMNSTORE INDEX r7_cs ON r7_indexed (Title)",
                "ALTER TABLE r7_indexed ADD CONSTRAINT r7_uq UNIQUE (Email)",
            ],
            _ => ["CREATE UNIQUE INDEX r7_partial ON r7_indexed (Email) WHERE Title <> ''", "CREATE INDEX r7_expr ON r7_indexed (lower(Title))"],
        };
        try
        {
            foreach (var sql in extra) (await Db.ExecuteSqlAsync(SqlText.Raw(sql))).ValueOrThrow();
            foreach (var level in new[] { SchemaSyncLevel.Additive, SchemaSyncLevel.Full })
            {
                var synced = (await Db.Schema.SyncAsync<R7Indexed>(new SchemaSyncOptions { Level = level, Force = true })).ValueOrThrow();
                Assert.All(synced.Tables, t => Assert.Empty(t.Applied));
            }
            // They are all still there: each statement fails as a duplicate.
            foreach (var sql in extra) Assert.True((await Db.ExecuteSqlAsync(SqlText.Raw(sql))).IsFailure, sql);
        }
        finally
        {
            await DropAsync("r7_indexed");
        }
    }
}
