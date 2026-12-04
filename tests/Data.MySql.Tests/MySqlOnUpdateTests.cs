using CL.Data;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.MySql.Tests;

[Table(Name = "my_touched")]
public sealed class Touched
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Size = 40)] public string Name { get; set; } = "";
    [Column(DefaultSql = "CURRENT_TIMESTAMP(6)")] public DateTime Changed { get; set; }
}

/// <summary>
/// <c>ON UPDATE CURRENT_TIMESTAMP</c> is not part of a model: it is read from the catalog and kept when a backup recreates
/// the table and when schema sync restates the column.
/// </summary>
[Collection("mysql")]
public sealed class MySqlOnUpdateTests(MySqlFixture fixture)
{
    private static string TempDirectory() => Path.Combine(Path.GetTempPath(), "cl-data-mysql-" + Guid.NewGuid().ToString("N")[..8]);

    [SkippableFact]
    public async Task On_update_current_timestamp_survives_restore_and_a_column_change()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.Admin.DropTableAsync("my_touched")).ThrowIfFailure();
        var directory = TempDirectory();
        try
        {
            (await db.ExecuteSqlAsync(SqlText.Raw("""
                CREATE TABLE my_touched (
                    Id int PRIMARY KEY,
                    Name varchar(20) NOT NULL,
                    Changed datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6))
                """))).ValueOrThrow();
            (await db.ExecuteSqlAsync(SqlText.Raw("INSERT INTO my_touched (Id, Name, Changed) VALUES (1, 'a', '2001-01-01 00:00:00')"))).ValueOrThrow();

            async Task<ColumnSchema> ChangedAsync() =>
                (await db.Provider.Introspector!.ReadTableAsync(db, "my_touched")).ValueOrThrow()!.Column("Changed")!;
            async Task<bool> TouchMovesAsync(string name)
            {
                (await db.ExecuteSqlAsync($"UPDATE my_touched SET Changed = {"2001-01-01 00:00:00"}, Name = {"reset"} WHERE Id = {1}")).ValueOrThrow();
                (await db.ExecuteSqlAsync($"UPDATE my_touched SET Name = {name} WHERE Id = {1}")).ValueOrThrow();
                return (await db.SqlScalarAsync<long>($"SELECT COUNT(*) FROM my_touched WHERE Changed > {"2020-01-01 00:00:00"}")).ValueOrThrow() == 1;
            }

            Assert.Equal("CURRENT_TIMESTAMP(6)", (await ChangedAsync()).OnUpdateSql);
            Assert.Equal("CURRENT_TIMESTAMP(6)", (await ChangedAsync()).DefaultSql);
            Assert.True(await TouchMovesAsync("b"));

            (await db.Backup.BackupAsync(directory, ["my_touched"])).ValueOrThrow();
            (await db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal("CURRENT_TIMESTAMP(6)", (await ChangedAsync()).OnUpdateSql);
            Assert.True(await TouchMovesAsync("c"));

            // The model widens Name: MySQL restates whole columns, and Changed keeps its ON UPDATE either way.
            (await db.Schema.SyncAsync<Touched>(new SchemaSyncOptions { Level = SchemaSyncLevel.Full, Force = true })).ValueOrThrow();
            Assert.Equal("CURRENT_TIMESTAMP(6)", (await ChangedAsync()).OnUpdateSql);
            Assert.True(await TouchMovesAsync("d"));
        }
        finally
        {
            (await db.Admin.DropTableAsync("my_touched")).ThrowIfFailure();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void An_on_update_value_other_than_current_timestamp_is_refused()
    {
        var generator = new CL.Data.MySql.MySqlDdlGenerator(new CL.Data.MySql.MySqlSqlDialect());
        var column = new ColumnSchema("Changed", "datetime(6)", false) { OnUpdateSql = "CURRENT_TIMESTAMP(6); DROP TABLE x" };
        var table = new TableSchema("t", null, [new ColumnSchema("Id", "int", false), column], ["Id"]);
        Assert.Throws<SqlRenderException>(() => generator.Generate(new CreateTableChange(table)));
        var ok = generator.Generate(new CreateTableChange(table with { Columns = [table.Columns[0], column with { OnUpdateSql = "CURRENT_TIMESTAMP(6)" }] }));
        Assert.Contains("ON UPDATE CURRENT_TIMESTAMP(6)", ok[0]);
    }
}
