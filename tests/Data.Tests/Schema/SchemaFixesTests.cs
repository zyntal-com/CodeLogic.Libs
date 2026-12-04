using CL.Data.MySql;
using CL.Data.PostgreSql;
using CL.Data.Schema;
using CL.Data.Sqlite;
using CL.Data.SqlServer;

namespace Data.Tests.Schema;

/// <summary>Plans and DDL for dropped foreign keys, filtered unique indexes, JSON columns and backup value expressions.</summary>
public sealed class SchemaFixesTests
{
    private static TableSchema Links(bool withUser, bool withKey, bool withIndex) =>
        new("links", null,
            withUser
                ? [new ColumnSchema("Id", "int", false), new ColumnSchema("UserId", "bigint", false), new ColumnSchema("Text", "varchar(40)", false)]
                : [new ColumnSchema("Id", "int", false), new ColumnSchema("Text", "varchar(40)", false)],
            ["Id"])
        {
            Indexes = withIndex ? [new IndexSchema("ix_links_user", false, ["UserId"])] : [],
            ForeignKeys = withKey ? [new ForeignKeySchema("fk_links_UserId", ["UserId"], "users", ["Id"])] : [],
        };

    [Fact]
    public void Dropping_a_foreign_key_column_drops_the_key_then_its_index_then_the_column()
    {
        var plan = SchemaDiff.Compare(Links(withUser: false, withKey: false, withIndex: false), Links(true, true, true), SchemaSyncLevel.Full);
        Assert.Equal([typeof(DropForeignKeyChange), typeof(DropIndexChange), typeof(DropColumnChange)], plan.Apply.Select(c => c.GetType()));
        Assert.Empty(plan.Pending);
    }

    [Fact]
    public void An_index_of_a_key_that_is_no_longer_declared_is_dropped_with_it_or_reported_with_it()
    {
        var desired = Links(withUser: true, withKey: false, withIndex: false);
        var additive = SchemaDiff.Compare(desired, Links(true, true, true), SchemaSyncLevel.Additive);
        Assert.Equal([typeof(DropForeignKeyChange), typeof(DropIndexChange)], additive.Apply.Select(c => c.GetType()));

        var safe = SchemaDiff.Compare(desired, Links(true, true, true), SchemaSyncLevel.Safe);
        Assert.Empty(safe.Apply);
        Assert.Equal([typeof(DropForeignKeyChange), typeof(DropIndexChange)], safe.Pending.Select(c => c.GetType()));
    }

    [Fact]
    public void An_index_that_backs_a_declared_foreign_key_is_kept()
    {
        // MySQL creates an index for a foreign key and refuses to drop it while the key exists.
        var plan = SchemaDiff.Compare(Links(withUser: true, withKey: true, withIndex: false), Links(true, true, true), SchemaSyncLevel.Full);
        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void A_unique_index_whose_null_filter_was_read_is_compared_with_the_models()
    {
        var model = new IndexSchema("ux", true, ["Code"]) { NullableColumns = ["Code"] };
        var filtered = new IndexSchema("ux", true, ["Code"]) { NullableColumns = ["code"], NullFilterKnown = true };
        var unfiltered = new IndexSchema("ux", true, ["Code"]) { NullFilterKnown = true };
        var notRead = new IndexSchema("ux", true, ["Code"]);

        Assert.True(model.SameShape(filtered));
        Assert.True(filtered.SameShape(model));
        Assert.False(model.SameShape(unfiltered));
        Assert.False(unfiltered.SameShape(model));
        Assert.True(model.SameShape(notRead));                                              // MySQL, PostgreSQL, SQLite: no filter to read
        Assert.True((model with { Unique = false }).SameShape(unfiltered with { Unique = false }));   // only unique indexes are filtered

        // The index that lost its filter is replaced, at the level that may drop an index.
        TableSchema Table(IndexSchema index) => new("t", "dbo", [new ColumnSchema("Id", "int", false), new ColumnSchema("Code", "nvarchar(20)", true)], ["Id"]) { Indexes = [index] };
        var plan = SchemaDiff.Compare(Table(model), Table(unfiltered), SchemaSyncLevel.Additive);
        Assert.Equal([typeof(DropIndexChange), typeof(CreateIndexChange)], plan.Apply.Select(c => c.GetType()));
        Assert.Equal(2, SchemaDiff.Compare(Table(model), Table(unfiltered), SchemaSyncLevel.Safe).Pending.Count);
        Assert.True(SchemaDiff.Compare(Table(model), Table(filtered), SchemaSyncLevel.Full).IsEmpty);
    }

    [Fact]
    public void SqlServer_drops_the_json_check_before_changing_a_json_columns_type_or_collation()
    {
        var ddl = SqlServerDataProvider.Instance.Ddl;
        var json = new ColumnSchema("Body", "nvarchar(max)", false) { Json = true, Collation = "Latin1_General_100_CI_AS" };
        var desired = new TableSchema("t", "dbo", [json], []);
        const string drop = "DECLARE @ck nvarchar(max) = N''; SELECT @ck = @ck + N'ALTER TABLE [dbo].[t] DROP CONSTRAINT ' + QUOTENAME(cc.name) + N'; ' " +
                            "FROM sys.check_constraints cc JOIN sys.columns c ON c.object_id = cc.parent_object_id AND c.column_id = cc.parent_column_id " +
                            "WHERE cc.parent_object_id = OBJECT_ID(N'[dbo].[t]') AND c.name = N'Body' AND cc.definition LIKE N'(isjson(%'; IF @ck <> N'' EXEC sp_executesql @ck;";

        // No longer JSON: the check goes and stays away.
        var plain = new ColumnSchema("Body", "nvarchar(200)", false);
        Assert.Equal([drop + " ALTER TABLE [dbo].[t] ALTER COLUMN [Body] nvarchar(200) COLLATE Latin1_General_100_CI_AS NOT NULL;"],
            ddl.Generate(new AlterColumnChange("t", "dbo", json, plain, desired)));

        // Still JSON with another collation: the check comes back when there was one.
        var recollated = json with { Collation = "Latin1_General_100_BIN2" };
        Assert.Equal([drop + " ALTER TABLE [dbo].[t] ALTER COLUMN [Body] nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL;" +
                      " IF @ck <> N'' ALTER TABLE [dbo].[t] ADD CHECK (ISJSON([Body]) = 1);"],
            ddl.Generate(new AlterColumnChange("t", "dbo", json, recollated, desired)));

        // Nullability alone is allowed with the check in place.
        Assert.Equal(["ALTER TABLE [dbo].[t] ALTER COLUMN [Body] nvarchar(max) COLLATE Latin1_General_100_CI_AS NULL"],
            ddl.Generate(new AlterColumnChange("t", "dbo", json, json with { Nullable = true }, desired)));
    }

    [Fact]
    public void Backup_and_restore_value_expressions_per_provider()
    {
        var doc = new ColumnSchema("Doc", "jsonb", true);
        var tags = new ColumnSchema("Tags", "varchar(20)[]", true);
        var name = new ColumnSchema("Name", "varchar(20)", false);
        var seen = new ColumnSchema("Seen", "timestamptz(6)", false);

        var postgres = PostgreSqlDataProvider.Instance.Ddl;
        Assert.Equal("\"Name\"", postgres.BackupColumn(name));
        Assert.Equal("@p0", postgres.RestoreValue(name, "@p0"));
        Assert.Equal("@p0", postgres.RestoreValue(seen, "@p0"));
        Assert.Equal("CAST(\"Doc\" AS text) AS \"Doc\"", postgres.BackupColumn(doc));
        Assert.Equal("CAST(@p1 AS jsonb)", postgres.RestoreValue(doc, "@p1"));
        Assert.Equal("CAST(\"Tags\" AS text) AS \"Tags\"", postgres.BackupColumn(tags));
        Assert.Equal("CAST(@p2 AS varchar(20)[])", postgres.RestoreValue(tags, "@p2"));

        foreach (var ddl in new[] { MySqlDataProvider.Instance.Ddl, SqlServerDataProvider.Instance.Ddl, SqliteDataProvider.Instance.Ddl })
        {
            Assert.Equal("@p0", ddl.RestoreValue(doc, "@p0"));
            Assert.True(ddl.Insertable(doc));
        }
        Assert.False(SqlServerDataProvider.Instance.Ddl.Insertable(new ColumnSchema("Stamp", "rowversion", false)));
        Assert.True(PostgreSqlDataProvider.Instance.Ddl.Insertable(new ColumnSchema("Stamp", "bigint", false)));
    }

    [Fact]
    public void Sqlite_carries_the_autoincrement_mark_through_a_restore()
    {
        var ddl = SqliteDataProvider.Instance.Ddl;
        var table = new TableSchema("it's", null, [new ColumnSchema("Id", "integer", false, Identity: true), new ColumnSchema("Name", "text", false)], ["Id"]);
        Assert.Equal("SELECT seq FROM sqlite_sequence WHERE name = 'it''s'", ddl.IdentityHighWaterSql(table));
        Assert.Equal(
        [
            "UPDATE sqlite_sequence SET seq = 41 WHERE name = 'it''s' AND seq < 41",
            "INSERT INTO sqlite_sequence (name, seq) SELECT 'it''s', 41 WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = 'it''s')",
        ], ddl.IdentityInsertTeardown(table, 41));
        Assert.Empty(ddl.IdentityInsertTeardown(table, null));

        // Without AUTOINCREMENT there is no mark to keep; the other providers set the counter from the rows.
        var plain = table with { Columns = [new ColumnSchema("Id", "integer", false), table.Columns[1]] };
        Assert.Null(ddl.IdentityHighWaterSql(plain));
        Assert.Empty(ddl.IdentityInsertTeardown(plain, 41));
        Assert.Null(PostgreSqlDataProvider.Instance.Ddl.IdentityHighWaterSql(table));
        Assert.Equal(PostgreSqlDataProvider.Instance.Ddl.IdentityInsertTeardown(table), PostgreSqlDataProvider.Instance.Ddl.IdentityInsertTeardown(table, 41));
    }
}
