using CL.Data;
using CL.Data.Configuration;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Query;
using CL.Data.Schema;
using CL.Data.Seeding;
using CL.Data.Sql;
using CL.Data.Writes;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>A parent with a generated key.</summary>
[Table(Name = "r5_parents")]
public sealed class R5Parent
{
    /// <summary>Key.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>A number.</summary>
    public int Amount { get; set; }
}

/// <summary>A child whose foreign key is 0 until it is linked.</summary>
[Table(Name = "r5_children")]
public sealed class R5Child
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Parent key.</summary>
    public long ParentId { get; set; }
}

/// <summary>An audited row.</summary>
[Table(Name = "r5_audited")]
public sealed class R5Audited
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Text.</summary>
    [Column(Size = 40)] public string? Text { get; set; }
    /// <summary>Last writer.</summary>
    [UpdatedBy, Column(Size = 40)] public string? ChangedBy { get; set; }
}

/// <summary>A row with a nullable version.</summary>
[Table(Name = "r5_versioned")]
public sealed class R5Versioned
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Version (null = never read).</summary>
    [ConcurrencyToken] public int? Version { get; set; }
}

/// <summary>A tenant's row.</summary>
[Table(Name = "r5_tenant_rows")]
public sealed class R5TenantRow
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Tenant.</summary>
    [TenantKey] public int TenantId { get; set; }
    /// <summary>A number.</summary>
    public int Value { get; set; }
}

// Structs are mapped by reflection on purpose: the test covers that path (CLD001 says so).
#pragma warning disable CLD001
/// <summary>A row struct filled through setters.</summary>
[DataRow]
public struct R5Row
{
    /// <summary>A number.</summary>
    public long Id { get; set; }
    /// <summary>A text.</summary>
    public string? Name { get; set; }
}
#pragma warning restore CLD001

/// <summary>Regression suite of audit round 5.</summary>
public abstract class AuditRound5Conformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private readonly struct Between(int low, int high)
    {
        public bool Contains(int value) => value >= low && value <= high;
    }

    private enum Kind { Zero, One }

    private sealed class User(string? name) : IDataUserAccessor
    {
        public string? CurrentUser => name;
    }

    private static readonly CollectionRelationship<R5Parent, R5Child, long> Children = new(p => p.Id, c => c.ParentId, (_, _) => { });

    private async Task FreshAsync<T>()
    {
        var map = CL.Data.Mapping.EntityAccessorRegistry.Get<T>().ValueOrThrow().Map;
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier(map.GetNames(Db.NamingPolicy).Table)}")).ValueOrThrow();
        (await Db.Schema.SyncAsync<T>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
    }

    [SkippableFact]
    public async Task Contains_on_a_type_that_is_no_collection_is_refused()
    {
        RequireProvider();
        var range = new Between(1, 10);
        Assert.Equal(DataErrors.TranslationFailedCode, (await Db.Query<Product>().Where(p => range.Contains(p.Stock)).ToListAsync()).Error!.Code);
        Assert.Equal(DataErrors.TranslationFailedCode, (await Db.Query<Product>().Where(p => !range.Contains(p.Stock)).DeleteAsync()).Error!.Code);
    }

    [SkippableFact]
    public async Task A_row_struct_with_setters_is_filled()
    {
        RequireProvider();
        var row = Assert.Single((await Db.SqlQueryAsync<R5Row>(SqlText.Raw("SELECT 7 AS Id, 'bob' AS Name"))).ValueOrThrow());
        Assert.Equal((7L, "bob"), (row.Id, row.Name));
    }

    [SkippableFact]
    public async Task An_existing_child_is_linked_to_a_new_parent_with_a_generated_key()
    {
        RequireProvider();
        await FreshAsync<R5Parent>();
        await FreshAsync<R5Child>();
        (await Db.Repository<R5Child>().InsertAsync(new R5Child { Id = 1 })).ValueOrThrow();

        var work = Db.CreateUnitOfWork();
        var child = Assert.Single((await work.LoadAsync<R5Child>(q => q)).ValueOrThrow());
        var parent = work.Add(new R5Parent { Amount = 3 }).ValueOrThrow();
        Assert.True(work.Relate(parent, child, Children).IsSuccess);
        Assert.Equal(2, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.NotEqual(0, parent.Id);
        Assert.Equal(parent.Id, (await Db.Repository<R5Child>().GetByIdAsync(1)).ValueOrThrow()!.ParentId);
        Assert.Equal(0, (await work.SaveChangesAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task The_key_of_a_new_row_can_change_until_it_is_saved()
    {
        RequireProvider();
        await FreshAsync<R5Child>();
        var work = Db.CreateUnitOfWork();
        var row = work.Add(new R5Child { Id = 1 }).ValueOrThrow();
        row.Id = 2;
        Assert.Equal(1, (await work.SaveChangesAsync()).ValueOrThrow());
        row.Id = 3;
        Assert.Equal(DataErrors.ValidationCode, (await work.SaveChangesAsync()).Error!.Code);
    }

    [SkippableFact]
    public async Task Updated_by_is_written_once_and_never_by_accident()
    {
        RequireProvider();
        await FreshAsync<R5Audited>();
        await using var known = Fixture.CreateDatabase(new DatabaseOptions { UserAccessor = new User("sys") });
        (await known.Repository<R5Audited>().InsertAsync(new R5Audited { Id = 1, Text = "a" })).ValueOrThrow();

        async Task<string?> By() => (await Db.Repository<R5Audited>().GetByIdAsync(1)).ValueOrThrow()!.ChangedBy;
        Assert.Equal("sys", await By());

        // No current user: a stub's null is not a value to store.
        (await Db.Repository<R5Audited>().UpdateAsync(new R5Audited { Id = 1, Text = "b" }, [x => x.Text])).ValueOrThrow();
        Assert.Equal("sys", await By());
        (await Db.Repository<R5Audited>().UpdateAsync(new R5Audited { Id = 1, ChangedBy = "job" }, [x => x.ChangedBy])).ValueOrThrow();
        Assert.Equal("job", await By());

        // Set explicitly while a user is known: the explicit value wins, as for UpdatedAt.
        Assert.Equal(1, (await known.Query<R5Audited>().Where(x => x.Id == 1).UpdateAsync(x => new R5Audited { Text = "c", ChangedBy = "me" })).ValueOrThrow());
        Assert.Equal("me", await By());
    }

    [SkippableFact]
    public async Task A_delete_checks_a_null_token_like_an_update_does()
    {
        RequireProvider();
        await FreshAsync<R5Versioned>();
        var repo = Db.Repository<R5Versioned>();
        (await repo.InsertAsync(new R5Versioned { Id = 1, Version = 4 })).ValueOrThrow();
        Assert.Equal(DataErrors.ConcurrencyCode, (await repo.DeleteAsync(new R5Versioned { Id = 1 })).Error!.Code);
        Assert.True((await repo.DeleteAsync((await repo.GetByIdAsync(1)).ValueOrThrow()!)).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Enums_are_bound_as_numbers_in_interpolated_sql()
    {
        RequireProvider();
        Assert.Equal(1, (await Db.SqlQueryAsync<int>($"SELECT 1 WHERE 1 = {Kind.One}")).ValueOrThrow().Single());
    }

    [SkippableFact]
    public async Task Locking_reads_can_count_and_remove_duplicates()
    {
        RequireProvider();
        await FreshAsync<R5Parent>();
        (await Db.Repository<R5Parent>().InsertManyAsync([new() { Amount = 1 }, new() { Amount = 1 }, new() { Amount = 2 }])).ValueOrThrow();
        (await Db.InTransactionAsync(async (tx, ct) =>
        {
            Assert.Equal(2L, (await tx.Query<R5Parent>().Where(x => x.Amount == 1).ForUpdate().CountAsync(ct)).ValueOrThrow());
            Assert.Equal(4, (await tx.Query<R5Parent>().ForUpdate().SumAsync(x => x.Amount, ct)).ValueOrThrow());
            Assert.Equal([1, 2], (await tx.Query<R5Parent>().ForUpdate().Select(x => x.Amount).Distinct().ToListAsync(ct)).ValueOrThrow().Order());
            return Result.Success();
        })).ThrowIfFailure();
        Assert.Equal([2], (await Db.Query<R5Parent>().Skip(1).Select(x => x.Amount).Distinct().ToListAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task One_statement_plan_serves_every_tenant_and_never_mixes_them()
    {
        RequireProvider();
        await FreshAsync<R5TenantRow>();
        const int tenants = 20;
        for (var t = 1; t <= tenants; t++)
            (await Db.ForTenant(t).Repository<R5TenantRow>().InsertAsync(new R5TenantRow { Id = t, Value = 5 })).ValueOrThrow();

        async Task<R5TenantRow> Read(int tenant, int value) =>
            Assert.Single((await Db.ForTenant(tenant).Query<R5TenantRow>().Where(x => x.Value == value).ToListAsync()).ValueOrThrow());

        for (var round = 0; round < 2; round++)
            for (var t = 1; t <= tenants; t++)
            {
                var row = await Read(t, 5);
                Assert.Equal((t, t), (row.Id, row.TenantId));
            }
        Assert.Equal(DataErrors.TenantMissingCode, (await Db.Query<R5TenantRow>().Where(x => x.Value == 5).ToListAsync()).Error!.Code);

        // A registered filter may depend on the tenant: such plans stay per tenant.
        await using var filtered = Fixture.CreateDatabase(new DatabaseOptions { Filters = [DataFilter.For<R5TenantRow>(x => x.Value < 100)] });
        for (var t = 1; t <= tenants; t++)
            Assert.Equal(t, Assert.Single((await filtered.ForTenant(t).Query<R5TenantRow>().Where(x => x.Value == 5).ToListAsync()).ValueOrThrow()).Id);
    }

    private sealed class Throwing(Func<CancellationToken, ValueTask<Result>> body) : DataSeed("r5-" + Guid.NewGuid().ToString("N"))
    {
        public override ValueTask<Result> SeedAsync(Database db, CancellationToken ct) => body(ct);
    }

    [SkippableFact]
    public async Task A_failed_seed_keeps_its_error_code()
    {
        RequireProvider();
        var duplicate = (await new SeedRunner(Db, [new Throwing(_ => ValueTask.FromResult(Result.Failure(DataErrors.DuplicateKey("taken"))))]).RunAsync()).Error!;
        Assert.Equal(DataErrors.DuplicateKeyCode, duplicate.Code);
        Assert.Contains("taken", duplicate.Details);

        // A cancellation that is not the caller's is a failure of the seed, not an exception.
        Assert.Equal(DataErrors.ValidationCode, (await new SeedRunner(Db, [new Throwing(_ => throw new OperationCanceledException("inner"))]).RunAsync()).Error!.Code);
        using var cts = new CancellationTokenSource();
        var cancelled = await new SeedRunner(Db, [new Throwing(ct => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return default; })]).RunAsync(cts.Token);
        Assert.Equal(DataErrors.CancelledCode, cancelled.Error!.Code);
    }

    [SkippableFact]
    public async Task A_backup_reads_every_table_from_one_snapshot()
    {
        RequireProvider();
        if (Db.Provider.Name == "sqlserver") (await Db.ExecuteSqlAsync(SqlText.Raw("ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON"))).ValueOrThrow();
        await FreshAsync<R5Parent>();
        (await Db.Repository<R5Parent>().InsertAsync(new R5Parent { Amount = 1 })).ValueOrThrow();

        await using var connection = await Db.Primary.DataSource.OpenConnectionAsync();
        await using var snapshot = await Db.Provider.BeginSnapshotAsync(connection, default);
        Assert.NotNull(snapshot);
        async Task<long> Count()
        {
            await using var command = connection.CreateCommand();
            command.Transaction = snapshot;
            command.CommandText = "SELECT COUNT(*) FROM r5_parents";
            return Convert.ToInt64(await command.ExecuteScalarAsync());
        }
        Assert.Equal(1, await Count());
        (await Db.Repository<R5Parent>().InsertAsync(new R5Parent { Amount = 2 })).ValueOrThrow();   // not blocked
        Assert.Equal(1, await Count());
    }
}
