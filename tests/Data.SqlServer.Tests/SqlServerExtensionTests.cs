using CL.Data;
using CL.Data.SqlServer;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;
using Data.Conformance;

namespace Data.SqlServer.Tests;

[Collection("sqlserver")]
public sealed class SqlServerExtensionTests(SqlServerFixture fixture)
{
    [SkippableFact]
    public async Task Sparse_column_is_created_introspected_and_changed_by_full_sync()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.Admin.DropTableAsync<SparseText>()).ThrowIfFailure();
        try
        {
            (await db.Schema.SyncAsync<SparseText>(new() { Force = true })).ValueOrThrow();
            var table = (await db.Provider.Introspector!.ReadTableAsync(db, "conf_sparse_hints")).ValueOrThrow()!;
            Assert.True(table.Column("Text")!.Sparse);
            Assert.Equal("Latin1_General_100_BIN2", table.Column("Text")!.Collation);
            (await db.Repository<SparseText>().InsertAsync(new() { Id = 42, Text = "hello" })).ValueOrThrow();
            var safe = (await db.Schema.SyncAsync<DenseText>(new() { Force = true, Level = SchemaSyncLevel.Safe })).ValueOrThrow();
            Assert.True(safe.HasDrift);
            (await db.Schema.SyncAsync<DenseText>(new() { Force = true, Level = SchemaSyncLevel.Full })).ValueOrThrow();
            table = (await db.Provider.Introspector!.ReadTableAsync(db, "conf_sparse_hints")).ValueOrThrow()!;
            Assert.False(table.Column("Text")!.Sparse);
            (await db.Schema.SyncAsync<SparseText>(new() { Force = true, Level = SchemaSyncLevel.Full })).ValueOrThrow();
            table = (await db.Provider.Introspector!.ReadTableAsync(db, "conf_sparse_hints")).ValueOrThrow()!;
            Assert.True(table.Column("Text")!.Sparse);
            Assert.Equal("hello", (await db.Repository<SparseText>().GetByIdAsync(42)).ValueOrThrow()!.Text);
            Assert.Equal(TableSyncOutcome.UpToDate, Assert.Single((await db.Schema.SyncAsync<SparseText>(new() { Force = true, Level = SchemaSyncLevel.Full })).ValueOrThrow().Tables).Outcome);
        }
        finally { (await db.Admin.DropTableAsync<SparseText>()).ThrowIfFailure(); }
    }

    [SkippableFact]
    public async Task Ordered_limited_delete_supports_composite_keys()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        await fixture.ResetAsync();
        var db = fixture.Db;
        (await db.Repository<ProductTag>().InsertManyAsync([
            new ProductTag { ProductId = 1, Tag = "a", Weight = 1 },
            new ProductTag { ProductId = 1, Tag = "b", Weight = 2 },
            new ProductTag { ProductId = 2, Tag = "a", Weight = 3 },
        ])).ValueOrThrow();
        Assert.Equal(2, (await db.Query<ProductTag>().OrderByDescending(t => t.Weight).Take(2).DeleteAsync(hard: true)).ValueOrThrow());
        var remaining = Assert.Single((await db.Query<ProductTag>().ToListAsync()).ValueOrThrow());
        Assert.Equal((1L, "a"), (remaining.ProductId, remaining.Tag));
    }

    [SkippableFact]
    public async Task Introspector_preserves_column_collation()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS dbo.conf_collation"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("CREATE TABLE dbo.conf_collation ([Name] nvarchar(50) COLLATE Latin1_General_100_BIN2 NOT NULL)"))).ValueOrThrow();
        try
        {
            var schema = (await db.Provider.Introspector!.ReadTableAsync(db, "conf_collation")).ValueOrThrow();
            Assert.Equal("Latin1_General_100_BIN2", schema!.Column("Name")!.Collation);
            var original = schema.Column("Name")!;
            var updated = original with { Collation = "Latin1_General_100_CI_AS" };
            var change = new AlterColumnChange(schema.Name, schema.Schema, original, updated, schema with { Columns = [updated] });
            var statement = Assert.Single(db.Provider.Ddl.Generate(change));
            (await db.ExecuteSqlAsync(SqlText.Raw(statement))).ValueOrThrow();
            var after = (await db.Provider.Introspector!.ReadTableAsync(db, "conf_collation")).ValueOrThrow()!;
            Assert.Equal("Latin1_General_100_CI_AS", after.Column("Name")!.Collation);
        }
        finally
        {
            (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE dbo.conf_collation"))).ValueOrThrow();
        }
    }

    [SkippableFact]
    public async Task Native_bulk_copy_preserves_explicit_nulls_in_columns_with_defaults()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        await fixture.ResetAsync();
        var db = fixture.Db;
        (await db.ExecuteSqlAsync(SqlText.Raw("ALTER TABLE dbo.conf_products ADD CONSTRAINT df_bulk_description DEFAULT 'default' FOR [Description]"))).ValueOrThrow();
        try
        {
            (await db.Bulk<Product>().InsertAsync([new Product { Sku = "null-bulk", Name = "bulk", Description = null }])).ValueOrThrow();
            Assert.Null((await db.Query<Product>().Where(p => p.Sku == "null-bulk").FirstOrDefaultAsync()).ValueOrThrow()!.Description);
        }
        finally
        {
            (await db.ExecuteSqlAsync(SqlText.Raw("ALTER TABLE dbo.conf_products DROP CONSTRAINT df_bulk_description"))).ValueOrThrow();
        }
    }

    [SkippableFact]
    public async Task Update_statistics_runs_on_the_entity_table()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        (await fixture.Db.SqlServer.UpdateStatisticsAsync<Product>()).ThrowIfFailure();
        (await fixture.Db.SqlServer.UpdateStatisticsAsync<Product>(fullScan: true)).ThrowIfFailure();
    }
}

/// <summary>A table with a JSON column for the ISJSON check.</summary>
[CL.Data.Table(Name = "conf_json_docs")]
public sealed class JsonDoc
{
    /// <summary>Identity.</summary>
    [CL.Data.Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>JSON text.</summary>
    [CL.Data.Column(DataType = CL.Data.DataType.Json)] public string Body { get; set; } = "{}";
}

[Collection("sqlserver")]
public sealed class SqlServerJsonCheckTests(SqlServerFixture fixture)
{
    [SkippableFact]
    public async Task Json_columns_reject_invalid_json()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.Admin.DropTableAsync<JsonDoc>()).ThrowIfFailure();
        (await db.Schema.SyncAsync<JsonDoc>()).ValueOrThrow();
        (await db.Repository<JsonDoc>().InsertAsync(new JsonDoc { Body = """{"a":1}""" })).ValueOrThrow();
        var bad = await db.Repository<JsonDoc>().InsertAsync(new JsonDoc { Body = "not json" });
        Assert.True(bad.IsFailure);
        Assert.Equal(CL.Data.Errors.DataErrors.ConstraintViolationCode, bad.Error!.Code);
        var again = (await db.Schema.SyncAsync<JsonDoc>()).ValueOrThrow();   // the check does not show up as drift
        (await db.Admin.DropTableAsync<JsonDoc>()).ThrowIfFailure();
    }
}

[Table(Name = "conf_sparse_hints")]
public sealed class SparseText
{
    [Column(Primary = true)] public int Id { get; set; }
    [SqlServerColumn(Sparse = true, Collation = "Latin1_General_100_BIN2")] public string? Text { get; set; }
}

[Table(Name = "conf_sparse_hints")]
public sealed class DenseText
{
    [Column(Primary = true)] public int Id { get; set; }
    [SqlServerColumn(Sparse = false, Collation = "Latin1_General_100_BIN2")] public string? Text { get; set; }
}
