using CL.Data.MySql;
using CL.Data.Sql;
using CodeLogic.Core.Results;
using Data.Conformance;

namespace Data.MySql.Tests;

[Collection("mysql")]
public sealed class MySqlExtensionTests(MySqlFixture fixture)
{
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
    }
}
