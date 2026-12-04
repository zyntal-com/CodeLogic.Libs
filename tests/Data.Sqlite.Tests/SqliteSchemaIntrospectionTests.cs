using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

namespace Data.Sqlite.Tests;

public sealed class SqliteSchemaIntrospectionTests
{
    private static Database Create() => Database.Create("catalog-test", SqliteDataProvider.Instance,
        new DataConnectionConfig { Provider = "sqlite", Database = ":memory:", Pooling = false }).ValueOrThrow();

    [Fact]
    public async Task Table_lookup_is_case_insensitive_and_reports_canonical_name()
    {
        await using var db = Create();
        (await db.ExecuteSqlAsync($"CREATE TABLE MixedCase (Id INTEGER PRIMARY KEY AUTOINCREMENT, Label TEXT NOT NULL DEFAULT 'new')")).ValueOrThrow();
        (await db.ExecuteSqlAsync($"CREATE INDEX IX_Label ON MixedCase(Label DESC)")).ValueOrThrow();

        var schema = (await db.Provider.Introspector!.ReadTableAsync(db, "mixedcase")).ValueOrThrow();
        Assert.NotNull(schema);
        Assert.Equal("MixedCase", schema.Name);
        Assert.Equal(["Id"], schema.PrimaryKey);
        Assert.True(schema.Column("Id")!.Identity);
        Assert.False(schema.Column("Label")!.Nullable);
        Assert.Equal("'new'", schema.Column("Label")!.DefaultSql);
        Assert.Equal(["Label"], Assert.Single(schema.Indexes).Columns);
        Assert.True(Assert.Single(schema.Indexes[0].Descending));
        Assert.Null((await db.Provider.Introspector!.ReadTableAsync(db, "missing")).ValueOrThrow());
    }

    [Fact]
    public async Task Implicit_foreign_keys_reference_the_parent_primary_key_in_key_order()
    {
        await using var db = Create();
        (await db.ExecuteSqlAsync($"CREATE TABLE Parent (A TEXT, B INTEGER, PRIMARY KEY (B, A))")).ValueOrThrow();
        (await db.ExecuteSqlAsync($"CREATE TABLE Child (X INTEGER, Y TEXT, CONSTRAINT FK_Parent FOREIGN KEY (X, Y) REFERENCES Parent)")).ValueOrThrow();
        (await db.ExecuteSqlAsync($"CREATE TABLE ExplicitChild (X INTEGER, Y TEXT, FOREIGN KEY (X, Y) REFERENCES Parent(B, A))")).ValueOrThrow();

        var schema = (await db.Provider.Introspector!.ReadTableAsync(db, "Child")).ValueOrThrow()!;
        var fk = Assert.Single(schema.ForeignKeys);
        Assert.Equal("FK_Parent", fk.Name);
        Assert.Equal(["X", "Y"], fk.Columns);
        Assert.Equal(["B", "A"], fk.ReferencedColumns);
        Assert.Equal("Parent", fk.ReferencedTable);
        var explicitSchema = (await db.Provider.Introspector!.ReadTableAsync(db, "ExplicitChild")).ValueOrThrow()!;
        Assert.True(fk.SameShape(Assert.Single(explicitSchema.ForeignKeys)));
    }
}

