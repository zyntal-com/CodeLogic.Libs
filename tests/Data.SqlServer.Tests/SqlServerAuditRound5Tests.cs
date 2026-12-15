using CL.Data;
using CL.Data.Errors;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.SqlServer.Tests;

[Table(Name = "r5_triggered")]
public sealed class Triggered
{
    [Column(Primary = true, AutoIncrement = true)] public int Id { get; set; }
    [Column(Size = 40)] public string Name { get; set; } = "";
    [ConcurrencyToken, Column(DataType = DataType.RowVersion)] public byte[] Version { get; set; } = [];
}

[Table(Name = "r5_prices")]
public sealed class Priced
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Precision = 10, Scale = 2)] public decimal Price { get; set; }
}

/// <summary>Tables with triggers, decimal filters and cancellation on SQL Server.</summary>
[Collection("sqlserver")]
public sealed class SqlServerAuditRound5LiveTests(SqlServerFixture fixture)
{
    private async Task FreshAsync<T>(string table)
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        (await fixture.Db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS " + table))).ValueOrThrow();
        (await fixture.Db.Schema.SyncAsync<T>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Entities_are_saved_to_a_table_with_triggers(bool inTransaction)
    {
        await FreshAsync<Triggered>("r5_triggered");
        var db = fixture.Db;
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS r5_trigger_log; CREATE TABLE r5_trigger_log (Id int IDENTITY(5000,1) PRIMARY KEY, What int)"))).ValueOrThrow();
        // The trigger's own insert has another identity, and its statements set another row count.
        (await db.ExecuteSqlAsync(SqlText.Raw("""
            CREATE TRIGGER r5_triggered_log ON r5_triggered AFTER INSERT, UPDATE, DELETE AS
            BEGIN INSERT INTO r5_trigger_log (What) SELECT Id FROM inserted; DELETE FROM r5_trigger_log WHERE What = -1; END
            """))).ValueOrThrow();

        async Task Use(CL.Data.Execution.Database on)
        {
            var repo = on.Repository<Triggered>();
            var row = (await repo.InsertAsync(new Triggered { Name = "a" })).ValueOrThrow();
            Assert.InRange(row.Id, 1, 100);
            Assert.Equal(8, row.Version.Length);

            var before = row.Version;
            row.Name = "b";
            (await repo.UpdateAsync(row)).ValueOrThrow();
            Assert.NotEqual(before, row.Version);
            var stored = (await repo.GetByIdAsync(row.Id)).ValueOrThrow()!;
            Assert.Equal("b", stored.Name);
            Assert.Equal(stored.Version, row.Version);

            // A stale token is still a conflict.
            Assert.Equal(DataErrors.ConcurrencyCode, (await repo.UpdateAsync(new Triggered { Id = row.Id, Name = "x", Version = before })).Error!.Code);

            var many = new Triggered[] { new() { Name = "m1" }, new() { Name = "m2" }, new() { Name = "m3" } };
            (await repo.InsertManyAsync(many)).ValueOrThrow();
            Assert.Equal(3, many.Select(m => m.Id).Distinct().Count());
            foreach (var m in many) Assert.Equal(m.Name, (await repo.GetByIdAsync(m.Id)).ValueOrThrow()!.Name);

            (await repo.UpsertAsync(new Triggered { Id = row.Id, Name = "c", Version = row.Version })).ValueOrThrow();
            (await repo.UpsertAsync(new Triggered { Id = 900, Name = "new" })).ValueOrThrow();
            Assert.Equal("new", (await repo.GetByIdAsync(900)).ValueOrThrow()!.Name);
            var chosen = (await repo.InsertAsync(new Triggered { Id = 950, Name = "own id" })).ValueOrThrow();
            Assert.Equal("own id", (await repo.GetByIdAsync(chosen.Id)).ValueOrThrow()!.Name);
            Assert.Equal("d", Assert.Single((await on.Query<Triggered>().Where(x => x.Id == row.Id).UpdateAndGetAsync(x => new Triggered { Name = "d" })).ValueOrThrow()).Name);
            Assert.True((await repo.DeleteAsync((await repo.GetByIdAsync(row.Id)).ValueOrThrow()!)).ValueOrThrow());
        }

        if (!inTransaction) await Use(db);
        else (await db.InTransactionAsync(async (tx, _) => { await Use(tx.Db); return Result.Success(); })).ThrowIfFailure();
    }

    [SkippableFact]
    public async Task A_filter_value_with_more_decimals_than_the_column_is_not_rounded()
    {
        await FreshAsync<Priced>("r5_prices");
        var db = fixture.Db;
        (await db.Repository<Priced>().InsertManyAsync([new() { Id = 1, Price = 10.00m }, new() { Id = 2, Price = 10.01m }])).ValueOrThrow();
        decimal exact = 10.005m, big = 12345678901234.5m;
        Assert.Equal([2], (await db.Query<Priced>().Where(p => p.Price > exact).ToListAsync()).ValueOrThrow().Select(p => p.Id));
        Assert.Equal([1], (await db.Query<Priced>().Where(p => p.Price < exact).ToListAsync()).ValueOrThrow().Select(p => p.Id));
        Assert.Empty((await db.Query<Priced>().Where(p => p.Price == exact).ToListAsync()).ValueOrThrow());
        Assert.Equal(2, (await db.Query<Priced>().Where(p => p.Price < big).ToListAsync()).ValueOrThrow().Count);
    }

    [SkippableFact]
    public async Task A_cancelled_statement_is_reported_as_cancelled()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        Assert.Equal(DataErrors.CancelledCode, (await fixture.Db.ExecuteSqlAsync(SqlText.Raw("WAITFOR DELAY '00:00:10'"), cts.Token)).Error!.Code);
    }

    [SkippableFact]
    public async Task A_changed_collation_is_applied_by_a_full_sync()
    {
        await FreshAsync<Priced>("r5_prices");
        var db = fixture.Db;
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE r5_prices; CREATE TABLE r5_prices (Id int NOT NULL PRIMARY KEY, Name nvarchar(20) COLLATE Latin1_General_CI_AS NULL)"))).ValueOrThrow();
        var current = (await db.Provider.Introspector!.ReadTableAsync(db, "r5_prices")).ValueOrThrow()!;
        var desired = current with { Columns = [.. current.Columns.Select(c => c.Name == "Name" ? c with { Collation = "Latin1_General_CS_AS" } : c)] };
        foreach (var change in SchemaDiff.Compare(desired, current, SchemaSyncLevel.Full).Apply)
            foreach (var sql in db.Provider.Ddl.Generate(change)) (await db.ExecuteSqlAsync(SqlText.Raw(sql))).ValueOrThrow();
        Assert.Equal("Latin1_General_CS_AS", (await db.Provider.Introspector!.ReadTableAsync(db, "r5_prices")).ValueOrThrow()!.Column("Name")!.Collation);
    }
}
