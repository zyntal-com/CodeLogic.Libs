using CL.Data;
using CL.Data.MySql;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;
using Data.Conformance;

namespace Data.MySql.Tests;

[Collection("mysql")]
public sealed class MySqlExtensionTests(MySqlFixture fixture)
{
    [SkippableFact]
    public async Task Column_charset_is_created_introspected_and_changed_by_full_sync()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.Admin.DropTableAsync<AsciiText>()).ThrowIfFailure();
        try
        {
            (await db.Schema.SyncAsync<AsciiText>(new() { Force = true })).ValueOrThrow();
            var table = (await db.Provider.Introspector!.ReadTableAsync(db, "conf_charset_hints")).ValueOrThrow()!;
            Assert.Equal("ascii", table.Column("Text")!.CharacterSet);
            Assert.Equal("ascii_bin", table.Column("Text")!.Collation);
            var row = new AsciiText { Id = 42, Text = "hello" };
            (await db.Repository<AsciiText>().InsertAsync(row)).ValueOrThrow();
            var safe = (await db.Schema.SyncAsync<Utf8Text>(new() { Force = true, Level = SchemaSyncLevel.Safe })).ValueOrThrow();
            Assert.True(safe.HasDrift);
            var full = (await db.Schema.SyncAsync<Utf8Text>(new() { Force = true, Level = SchemaSyncLevel.Full })).ValueOrThrow();
            Assert.False(full.HasDrift);
            table = (await db.Provider.Introspector!.ReadTableAsync(db, "conf_charset_hints")).ValueOrThrow()!;
            Assert.Equal("utf8mb4", table.Column("Text")!.CharacterSet);
            Assert.Equal("utf8mb4_bin", table.Column("Text")!.Collation);
            Assert.Equal("hello", (await db.Repository<Utf8Text>().GetByIdAsync(42)).ValueOrThrow()!.Text);
            Assert.Equal(TableSyncOutcome.UpToDate, Assert.Single((await db.Schema.SyncAsync<Utf8Text>(new() { Force = true, Level = SchemaSyncLevel.Full })).ValueOrThrow().Tables).Outcome);
        }
        finally { (await db.Admin.DropTableAsync<AsciiText>()).ThrowIfFailure(); }
    }

    [SkippableFact]
    public async Task Bulk_copy_falls_back_on_a_nontransactional_table()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        Skip.If((await db.SqlScalarAsync<long>($"SELECT @@local_infile")).ValueOrThrow() == 0, "MySQL local_infile is off.");
        await fixture.ResetAsync();
        (await db.ExecuteSqlAsync(SqlText.Raw("ALTER TABLE conf_tags ENGINE=MyISAM"))).ValueOrThrow();
        try
        {
            var receipt = (await db.Bulk<ProductTag>().InsertAsync([new() { ProductId = 1, Tag = "fallback" }])).ValueOrThrow();
            Assert.False(receipt.Native);
            Assert.Equal(1, receipt.Rows);
        }
        finally
        {
            (await db.ExecuteSqlAsync(SqlText.Raw("ALTER TABLE conf_tags ENGINE=InnoDB"))).ValueOrThrow();
        }
    }

    [SkippableFact]
    public async Task Optimize_and_analyze_report_per_table_messages()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var optimized = (await fixture.Db.MySql.OptimizeTableAsync<Product>()).ValueOrThrow();
        Assert.NotEmpty(optimized);
        Assert.All(optimized, m => Assert.Equal("optimize", m.Operation));
        var analyzed = (await fixture.Db.MySql.AnalyzeTableAsync<Product>()).ValueOrThrow();
        Assert.Contains(analyzed, m => m.Type == "status");
        var checkedTable = (await fixture.Db.MySql.CheckTableAsync<Product>()).ValueOrThrow();
        Assert.Contains(checkedTable, m => m.Type == "status");
    }

    [SkippableFact]
    public async Task Introspection_reports_row_format_and_handles_missing_tables()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        var introspector = MySqlDataProvider.Instance.Introspector;
        var table = (await introspector.ReadTableAsync(db, "conf_products")).ValueOrThrow();
        Assert.NotNull(table);
        Assert.NotEmpty(table!.Options["row_format"]);
        Assert.Null((await introspector.ReadTableAsync(db, "conf_does_not_exist")).ValueOrThrow());
        Assert.Contains("conf_products", (await introspector.ListTablesAsync(db)).ValueOrThrow());
    }
}

[Table(Name = "conf_charset_hints")]
public sealed class AsciiText
{
    [Column(Primary = true)] public int Id { get; set; }
    [MySqlColumn(Charset = "ascii", Collation = "ascii_bin")] public string? Text { get; set; }
}

[Table(Name = "conf_charset_hints")]
public sealed class Utf8Text
{
    [Column(Primary = true)] public int Id { get; set; }
    [MySqlColumn(Charset = "utf8mb4", Collation = "utf8mb4_bin")] public string? Text { get; set; }
}
