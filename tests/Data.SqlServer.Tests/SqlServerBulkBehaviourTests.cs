using CL.Data;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Sql;
using CL.Data.SqlServer;
using CodeLogic.Core.Results;

namespace Data.SqlServer.Tests;

/// <summary>Rows that go through <c>SqlBulkCopy</c> (InsertMany from <c>BulkThreshold</c> rows) behave like ordinary inserts.</summary>
[Collection("sqlserver")]
public sealed class SqlServerBulkBehaviourTests(SqlServerFixture fixture)
{
    [Table(Name = "bulk_trig_items")]
    public sealed class BulkTrigItem
    {
        [Column(Primary = true)] public int Id { get; set; }
        public int Qty { get; set; }
    }

    private const int Threshold = 10;

    private async Task<Database> OpenAsync()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = Database.Create("mssql-bulk-" + Guid.NewGuid().ToString("N")[..8], SqlServerDataProvider.Instance, new DataConnectionConfig
        {
            Provider = "sqlserver", ConnectionString = fixture.Db.Config.ConnectionString, BulkThreshold = Threshold,
            SqlServer = new() { TrustServerCertificate = true, Encrypt = false },
        }).ValueOrThrow();
        foreach (var sql in new[]
        {
            "DROP TABLE IF EXISTS dbo.bulk_trig_items",
            "DROP TABLE IF EXISTS dbo.bulk_trig_audit",
            "CREATE TABLE dbo.bulk_trig_items (Id int NOT NULL PRIMARY KEY, Qty int NOT NULL CONSTRAINT ck_bulk_trig_qty CHECK (Qty >= 0))",
            "CREATE TABLE dbo.bulk_trig_audit (ItemId int NOT NULL)",
            "CREATE TRIGGER dbo.trg_bulk_trig_items ON dbo.bulk_trig_items AFTER INSERT AS BEGIN SET NOCOUNT ON; INSERT INTO dbo.bulk_trig_audit (ItemId) SELECT Id FROM inserted; END",
        })
            (await db.ExecuteSqlAsync(SqlText.Raw(sql))).ValueOrThrow();
        return db;
    }

    private static async Task DropAsync(Database db)
    {
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS dbo.bulk_trig_items"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS dbo.bulk_trig_audit"))).ValueOrThrow();
    }

    private static List<BulkTrigItem> Rows(int from, int count, int qty = 1) =>
        Enumerable.Range(from, count).Select(i => new BulkTrigItem { Id = i, Qty = qty }).ToList();

    private static async Task<int> Count(Database db, string table) => (await db.SqlScalarAsync<int>(SqlText.Raw($"SELECT COUNT(*) FROM dbo.{table}"))).ValueOrThrow();

    [SkippableFact]
    public async Task Insert_triggers_fire_below_and_at_the_bulk_threshold()
    {
        await using var db = await OpenAsync();
        try
        {
            var repo = db.Repository<BulkTrigItem>();
            Assert.Equal(Threshold - 1, (await repo.InsertManyAsync(Rows(1, Threshold - 1))).ValueOrThrow());   // ordinary inserts
            Assert.Equal(Threshold - 1, await Count(db, "bulk_trig_audit"));

            Assert.Equal(Threshold, (await repo.InsertManyAsync(Rows(100, Threshold))).ValueOrThrow());         // bulk copy
            Assert.Equal(2 * Threshold - 1, await Count(db, "bulk_trig_items"));
            Assert.Equal(2 * Threshold - 1, await Count(db, "bulk_trig_audit"));

            Assert.Equal(50, (await db.Bulk<BulkTrigItem>().InsertAsync(Rows(1000, 50))).ValueOrThrow().Rows);
            Assert.Equal(2 * Threshold - 1 + 50, await Count(db, "bulk_trig_audit"));
        }
        finally { await DropAsync(db); }
    }

    [SkippableFact]
    public async Task Check_constraints_are_validated_and_stay_trusted()
    {
        await using var db = await OpenAsync();
        try
        {
            var rows = Rows(1, Threshold);
            rows[^1].Qty = -1;
            var result = await db.Repository<BulkTrigItem>().InsertManyAsync(rows);
            Assert.True(result.IsFailure);                                   // the CHECK constraint rejects the batch
            Assert.Equal(0, await Count(db, "bulk_trig_items"));
            Assert.Equal(0, await Count(db, "bulk_trig_audit"));

            Assert.Equal(Threshold, (await db.Repository<BulkTrigItem>().InsertManyAsync(Rows(1, Threshold))).ValueOrThrow());
            Assert.False((await db.SqlScalarAsync<bool>(SqlText.Raw("SELECT is_not_trusted FROM sys.check_constraints WHERE name = 'ck_bulk_trig_qty'"))).ValueOrThrow());
        }
        finally { await DropAsync(db); }
    }
}
