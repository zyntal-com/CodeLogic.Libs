using CL.Data;
using CL.Data.Configuration;
using CL.Data.Errors;
using CL.Data.Migrations;
using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CL.Data.Translation;
using CodeLogic.Core.Results;

namespace Data.Sqlite.Tests;

[Table(Name = "native_items")]
public partial class NativeItem
{
    [Column(Primary = true)] public long Id { get; set; }
    public long Value { get; set; }
    public string Label { get; set; } = "";
}

[Table(Name = "native_items")]
public partial class NativeItemWithoutLabel
{
    [Column(Primary = true)] public long Id { get; set; }
    public long Value { get; set; }
}

[Table(Name = "fts_documents")]
public partial class FtsDocument
{
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
}

[Table(Name = "nocase_users")]
public partial class NoCaseUser
{
    [Column(Primary = true)] public long Id { get; set; }
    [Column(Size = 200, Unique = true), SqliteColumn(Collation = "NOCASE")] public string Email { get; set; } = "";
    [Column(Index = true), SqliteColumn(Collation = "NOCASE")] public string Nick { get; set; } = "";
}

public sealed class SqliteNativeSchemaTests
{
    [Fact]
    public async Task Modelled_indexes_on_collated_columns_stay_in_sync()
    {
        await using var db = Create();
        (await db.Schema.SyncAsync<NoCaseUser>()).ValueOrThrow();

        // The indexes inherit the column's collation; they are still the model's own indexes, not native ones.
        Assert.True((await db.Schema.PlanAsync<NoCaseUser>()).ValueOrThrow().IsEmpty);
        (await db.Schema.SyncAsync<NoCaseUser>(new SchemaSyncOptions { Level = SchemaSyncLevel.Full, Force = true })).ValueOrThrow();
        var table = (await db.Provider.Introspector!.ReadTableAsync(db, "nocase_users")).ValueOrThrow()!;
        Assert.Equal(2, table.Indexes.Count);
    }

    private static Database Create() => Database.Create("native-schema", SqliteDataProvider.Instance,
        new DataConnectionConfig { Provider = "sqlite", Database = ":memory:", Pooling = false }).ValueOrThrow();

    private static async Task SetupAsync(Database db)
    {
        (await db.ExecuteSqlAsync(SqlText.Raw("""
            CREATE TABLE native_items (
                Id INTEGER PRIMARY KEY,
                Value TEXT NOT NULL CONSTRAINT Positive CHECK (CAST(Value AS INTEGER) >= 0),
                Doubled integer GENERATED ALWAYS AS (CAST(Value AS INTEGER) * 2) STORED, -- preserve ordinal and comment
                Label TEXT COLLATE NOCASE NOT NULL,
                Decorated TEXT AS (Label || ',)') VIRTUAL,
                CONSTRAINT ValidLabel CHECK (length(Label) > 0),
                UNIQUE (Doubled, Label)
            );
            """))).ValueOrThrow();
        (await db.ExecuteSqlAsync($"CREATE TABLE audit (ItemId INTEGER NOT NULL)" )).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("CREATE TRIGGER audit_items AFTER INSERT ON native_items BEGIN INSERT INTO audit(ItemId) VALUES (NEW.Id); END"))).ValueOrThrow();
        (await db.ExecuteSqlAsync($"CREATE INDEX ix_native_expression ON native_items(lower(Label))")).ValueOrThrow();
        (await db.ExecuteSqlAsync($"CREATE INDEX ix_native_partial ON native_items(Value) WHERE Value <> 0")).ValueOrThrow();
        (await db.ExecuteSqlAsync($"CREATE INDEX ix_native_collated ON native_items(Label COLLATE NOCASE)")).ValueOrThrow();
        (await db.ExecuteSqlAsync($"CREATE INDEX ix_native_generated ON native_items(Decorated)")).ValueOrThrow();
        (await db.ExecuteSqlAsync($"INSERT INTO native_items (Id, Value, Label) VALUES (1, 3, 'one')")).ValueOrThrow();
    }

    [Fact]
    public async Task Catalog_metadata_survives_record_copies_but_not_portable_serialization()
    {
        await using var db = Create();
        await SetupAsync(db);
        var actual = (await db.Provider.Introspector!.ReadTableAsync(db, "native_items")).ValueOrThrow()!;
        var copy = actual with { Comment = "copied" };
        Assert.Same(actual.NativeMetadata, copy.NativeMetadata);
        var ddl = (SqliteDdlGenerator)db.Provider.Ddl;
        var statements = ddl.Rebuild(copy);
        Assert.Contains(statements, sql => sql.Contains("CREATE TRIGGER audit_items", StringComparison.Ordinal));
        var json = System.Text.Json.JsonSerializer.Serialize(copy);
        Assert.DoesNotContain("NativeMetadata", json);
        var restored = System.Text.Json.JsonSerializer.Deserialize<TableSchema>(json)!;
        Assert.Null(restored.NativeMetadata);
        Assert.Throws<SqlRenderException>(() => ddl.Rebuild(restored));
    }

    [Fact]
    public async Task Full_sync_preserves_native_definitions_and_generated_values()
    {
        await using var db = Create();
        await SetupAsync(db);
        var report = (await db.Schema.SyncAsync<NativeItem>(new SchemaSyncOptions { Level = SchemaSyncLevel.Full, Force = true })).ValueOrThrow();
        Assert.Equal(TableSyncOutcome.Altered, Assert.Single(report.Tables).Outcome);
        Assert.Equal(6L, (await db.SqlScalarAsync<long>($"SELECT Doubled FROM native_items WHERE Id = 1")).ValueOrThrow());
        Assert.Equal(2L, (await db.SqlScalarAsync<long>($"SELECT cid FROM pragma_table_xinfo('native_items') WHERE name = 'Doubled'")).ValueOrThrow());
        Assert.Equal("one,)", (await db.SqlScalarAsync<string>($"SELECT Decorated FROM native_items WHERE Id = 1")).ValueOrThrow());
        Assert.Equal(1L, (await db.SqlScalarAsync<long>($"SELECT count(*) FROM audit")).ValueOrThrow());
        Assert.Equal(5L, (await db.SqlScalarAsync<long>($"SELECT count(*) FROM sqlite_master WHERE type = 'index' AND tbl_name = 'native_items'")).ValueOrThrow());
        Assert.Equal("integer", (await db.SqlScalarAsync<string>($"SELECT type FROM pragma_table_info('native_items') WHERE name = 'Value'")).ValueOrThrow()!.ToLowerInvariant());
        // Both column and table checks remain enforced; copying the old rows did not fire the restored trigger.
        Assert.True((await db.ExecuteSqlAsync($"INSERT INTO native_items (Id, Value, Label) VALUES (2, -1, 'negative')")).IsFailure);
        Assert.True((await db.ExecuteSqlAsync($"INSERT INTO native_items (Id, Value, Label) VALUES (2, 4, '')")).IsFailure);
        (await db.ExecuteSqlAsync($"INSERT INTO native_items (Id, Value, Label) VALUES (2, 4, 'Two')")).ValueOrThrow();
        Assert.Equal(2L, (await db.SqlScalarAsync<long>($"SELECT count(*) FROM audit")).ValueOrThrow());
        Assert.True((await db.ExecuteSqlAsync($"INSERT INTO native_items (Id, Value, Label) VALUES (3, 4, 'two')")).IsFailure);
        Assert.Equal(1L, (await db.SqlScalarAsync<long>($"SELECT count(*) FROM native_items WHERE Label = 'two'")).ValueOrThrow());
        Assert.True((await db.Schema.PlanAsync<NativeItem>()).ValueOrThrow().IsEmpty);
    }

    private sealed class NativeSyncMigration() : Migration("1.0.0", 1, "Upgrade native item value type")
    {
        public override async ValueTask<Result> UpAsync(IMigrationContext context, CancellationToken ct)
        {
            var plan = await context.SyncTableAsync<NativeItem>(SchemaSyncLevel.Full, ct);
            return plan.IsSuccess ? Result.Success() : plan.Error!;
        }
    }

    [Fact]
    public async Task Migration_sync_preserves_native_schema_objects()
    {
        await using var db = Create();
        await SetupAsync(db);
        Assert.Single((await db.Migrations([new NativeSyncMigration()]).MigrateAsync()).ValueOrThrow().Applied);
        Assert.Equal(6L, (await db.SqlScalarAsync<long>($"SELECT Doubled FROM native_items WHERE Id = 1")).ValueOrThrow());
        Assert.Equal(1L, (await db.SqlScalarAsync<long>($"SELECT count(*) FROM audit")).ValueOrThrow());
        Assert.Equal(1L, (await db.SqlScalarAsync<long>($"SELECT count(*) FROM sqlite_master WHERE type = 'trigger' AND name = 'audit_items'")).ValueOrThrow());
    }

    [Fact]
    public async Task Dropping_a_native_dependency_returns_an_unsupported_result_without_changing_rows()
    {
        await using var db = Create();
        await SetupAsync(db);
        var sync = await db.Schema.SyncAsync<NativeItemWithoutLabel>(new SchemaSyncOptions { Level = SchemaSyncLevel.Full, Force = true });
        Assert.True(sync.IsFailure);
        Assert.Equal(DataErrors.UnsupportedCode, sync.Error!.Code);
        Assert.Equal("one", (await db.SqlScalarAsync<string>($"SELECT Label FROM native_items")).ValueOrThrow());
        Assert.Equal(1L, (await db.SqlScalarAsync<long>($"SELECT count(*) FROM audit")).ValueOrThrow());
    }

    [Fact]
    public async Task Full_text_match_filters_fts5_column_using_parameterized_terms()
    {
        await using var db = Create();
        Assert.True(db.Provider.Capabilities.FullText);
        (await db.ExecuteSqlAsync($"CREATE VIRTUAL TABLE fts_documents USING fts5(Title, Body)")).ValueOrThrow();
        (await db.ExecuteSqlAsync($"INSERT INTO fts_documents (Title, Body) VALUES ('one', 'orange apple'), ('two', 'green pear')")).ValueOrThrow();
        var term = "apple";
        var rows = (await db.Query<FtsDocument>().Where(d => SqlFn.FullText.Match(d.Body, term)).ToListAsync()).ValueOrThrow();
        Assert.Equal("one", Assert.Single(rows).Title);
    }
}
