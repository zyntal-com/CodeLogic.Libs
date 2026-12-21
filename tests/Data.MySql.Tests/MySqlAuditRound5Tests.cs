using CL.Data;
using CL.Data.MySql;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.MySql.Tests;

[Table(Name = "r5_widened")]
public sealed class Widened
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(Size = 80)] public string Name { get; set; } = "";
    public long Amount { get; set; }
}

/// <summary>Widened columns, ENUM/SET members and sessions handed to the caller.</summary>
[Collection("mysql")]
public sealed class MySqlAuditRound5LiveTests(MySqlFixture fixture)
{
    [Theory]
    [InlineData("ENUM('Active', 'On Hold')", "enum('Active','On Hold')")]
    [InlineData("set( 'It''s, A' ,'b' )", "set('It''s, A','b')")]
    [InlineData("VARCHAR(20)", "varchar(20)")]
    public void Members_keep_their_case_and_spaces(string declared, string expected) =>
        Assert.Equal(expected, MySqlDataProvider.Instance.NormalizeStoreType(declared));

    [Fact]
    public void Carried_defaults_fit_the_new_type()
    {
        static string Alter(ColumnSchema from, ColumnSchema to)
        {
            var old = new TableSchema("t", null, [from], []);
            return MySqlDataProvider.Instance.Ddl.Generate(Assert.Single(SchemaDiff.Compare(old with { Columns = [to] }, old, SchemaSyncLevel.Full).Apply)).Single(s => s.StartsWith("ALTER", StringComparison.Ordinal));
        }

        Assert.Equal("ALTER TABLE `t` MODIFY COLUMN `c` text NULL DEFAULT ('x')",
            Alter(new("c", "varchar(20)", true) { DefaultSql = "'x'" }, new("c", "text", true)));
        Assert.DoesNotContain("DEFAULT", Alter(new("c", "varchar(20)", true) { DefaultSql = "'x'" }, new("c", "int", true)));
        Assert.DoesNotContain("DEFAULT", Alter(new("c", "varchar(20)", true) { DefaultSql = "NULL" }, new("c", "varchar(30)", false)));
    }

    [SkippableFact]
    public async Task Widening_a_column_keeps_its_default_and_comment()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS r5_widened"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw(
            "CREATE TABLE r5_widened (Id int PRIMARY KEY, Name varchar(20) NOT NULL DEFAULT 'none' COMMENT 'the ''name'' \\\\', Amount int NOT NULL DEFAULT 7)"))).ValueOrThrow();
        (await db.Schema.SyncAsync<Widened>(new SchemaSyncOptions { Level = SchemaSyncLevel.Full, Force = true })).ValueOrThrow();

        (await db.ExecuteSqlAsync(SqlText.Raw("INSERT INTO r5_widened (Id) VALUES (1)"))).ValueOrThrow();
        var row = (await db.Repository<Widened>().GetByIdAsync(1)).ValueOrThrow()!;
        Assert.Equal(("none", 7L), (row.Name, row.Amount));
        var name = (await db.Provider.Introspector!.ReadTableAsync(db, "r5_widened")).ValueOrThrow()!.Column("Name")!;
        Assert.Equal(("varchar(80)", "the 'name' \\"), (name.StoreType, name.Comment));
    }

    [SkippableFact]
    public async Task Statements_the_caller_prepared_do_not_outlive_the_callback()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        for (var i = 0; i < 4; i++)
        {
            var value = (await fixture.Db.WithConnectionAsync(async (connection, _, ct) =>
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT 41 + 1";
                if (i % 2 == 0) await command.PrepareAsync(ct);
                return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
            })).ValueOrThrow();
            Assert.Equal(42, value);
        }
    }
}
