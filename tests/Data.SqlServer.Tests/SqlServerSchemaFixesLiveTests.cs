using CL.Data;
using CL.Data.Backup;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Schema;
using CL.Data.Sql;
using CL.Data.SqlServer;
using CodeLogic.Core.Results;

namespace Data.SqlServer.Tests;

/// <summary>A table with a server-filled rowversion and an xml column.</summary>
[Table(Name = "fix_stamped")]
public sealed class FixStamped
{
    /// <summary>Identity.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Name.</summary>
    [Column(Size = 40)] public string Name { get; set; } = "";
    /// <summary>Server-filled version.</summary>
    [ConcurrencyToken] [Column(DataType = DataType.RowVersion)] public byte[] Stamp { get; set; } = [];
    /// <summary>XML.</summary>
    [Column(DataType = DataType.Xml)] public string? Markup { get; set; }
}

/// <summary>A unique index over a nullable column.</summary>
[Table(Name = "fix_codes")]
public sealed class FixCode
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Optional unique code.</summary>
    [Column(Size = 20)] [Index(Name = "ux_fix_codes_code", Unique = true)] public string? Code { get; set; }
}

/// <summary>First shape of <c>fix_json</c>: two JSON columns.</summary>
[Table(Name = "fix_json")]
public sealed class FixJson
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>JSON that is dropped later.</summary>
    [Column(DataType = DataType.Json)] public string Body { get; set; } = "{}";
    /// <summary>JSON that changes later.</summary>
    [Column(DataType = DataType.Json)] public string Meta { get; set; } = "{}";
}

/// <summary><c>fix_json</c> without <c>Body</c>; <c>Meta</c> is nullable and has another collation.</summary>
[Table(Name = "fix_json")]
public sealed class FixJsonChanged
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Still JSON.</summary>
    [Column(DataType = DataType.Json)] [SqlServerColumn(Collation = "Latin1_General_100_BIN2")] public string? Meta { get; set; }
}

/// <summary><c>fix_json</c> with <c>Meta</c> as a plain sized string.</summary>
[Table(Name = "fix_json")]
public sealed class FixJsonPlain
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>No longer JSON.</summary>
    [Column(Size = 200)] public string? Meta { get; set; }
}

/// <summary>SQL Server specifics of backup/restore and sync: rowversion, filtered unique indexes and JSON checks.</summary>
[Collection("sqlserver")]
public sealed class SqlServerSchemaFixesLiveTests(SqlServerFixture fixture)
{
    private Database Db => fixture.Db;

    private static SchemaSyncOptions At(SchemaSyncLevel level) => new() { Level = level, Force = true };

    private static string TempDirectory() => Path.Combine(Path.GetTempPath(), "cl-data-mssql-" + Guid.NewGuid().ToString("N")[..8]);

    private async Task<string?> FilterAsync(string index) =>
        (await Db.SqlScalarAsync<string>($"SELECT filter_definition FROM sys.indexes WHERE name = {index}")).ValueOrThrow();

    private async Task<long> ChecksAsync(string table) =>
        (await Db.SqlScalarAsync<long>($"SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID({"dbo." + table})")).ValueOrThrow();

    [Theory]
    [InlineData(null, "")]
    [InlineData("([Code] IS NOT NULL)", "Code")]
    [InlineData("([a] IS NOT NULL AND [b] IS NOT NULL AND [we]]ird] IS NOT NULL)", "a,b,we]ird")]
    [InlineData("([b]>(5))", null)]
    [InlineData("([a] IS NOT NULL OR [b] IS NOT NULL)", null)]
    public void Not_null_filters_are_read_and_other_filters_are_left_alone(string? filter, string? expected) =>
        Assert.Equal(expected?.Split(',', StringSplitOptions.RemoveEmptyEntries), SqlServerSchemaIntrospector.NotNullColumns(filter));

    [SkippableFact]
    public async Task A_table_with_a_rowversion_and_xml_column_is_restored()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        (await Db.Admin.DropTableAsync<FixStamped>()).ThrowIfFailure();
        var directory = TempDirectory();
        try
        {
            (await Db.Schema.SyncAsync<FixStamped>(At(SchemaSyncLevel.Safe))).ValueOrThrow();
            (await Db.Repository<FixStamped>().InsertAsync(new FixStamped { Name = "a", Markup = "<a>x</a>" })).ValueOrThrow();
            (await Db.Repository<FixStamped>().InsertAsync(new FixStamped { Name = "b" })).ValueOrThrow();

            (await Db.Backup.BackupAsync(directory, ["fix_stamped"])).ValueOrThrow();
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();   // the server fills Stamp again: it cannot be inserted

            var rows = (await Db.Query<FixStamped>().OrderBy(r => r.Id).ToListAsync()).ValueOrThrow();
            Assert.Equal([(1L, "a", "<a>x</a>"), (2L, "b", null)], rows.Select(r => (r.Id, r.Name, r.Markup)));
            Assert.All(rows, r => Assert.Equal(8, r.Stamp.Length));
            Assert.Equal("rowversion", (await Db.Provider.Introspector!.ReadTableAsync(Db, "fix_stamped")).ValueOrThrow()!.Column("Stamp")!.StoreType);
            Assert.Equal(3L, (await Db.Repository<FixStamped>().InsertAsync(new FixStamped { Name = "c" })).ValueOrThrow().Id);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            (await Db.Admin.DropTableAsync<FixStamped>()).ThrowIfFailure();
        }
    }

    [SkippableFact]
    public async Task The_null_filter_of_a_unique_index_is_read_restored_and_repaired()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        (await Db.Admin.DropTableAsync<FixCode>()).ThrowIfFailure();
        var directory = TempDirectory();
        try
        {
            (await Db.Schema.SyncAsync<FixCode>(At(SchemaSyncLevel.Safe))).ValueOrThrow();
            foreach (var (id, code) in new[] { (1, "A"), (2, (string?)null), (3, null) })
                (await Db.Repository<FixCode>().InsertAsync(new FixCode { Id = id, Code = code })).ValueOrThrow();

            var index = Assert.Single((await Db.Provider.Introspector!.ReadTableAsync(Db, "fix_codes")).ValueOrThrow()!.Indexes);
            Assert.True(index.NullFilterKnown);
            Assert.Equal(["Code"], index.NullableColumns);

            // Restore keeps the filter, so the two rows without a code come back.
            (await Db.Backup.BackupAsync(directory, ["fix_codes"])).ValueOrThrow();
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal(3L, (await Db.Query<FixCode>().CountAsync()).ValueOrThrow());
            Assert.Equal("([Code] IS NOT NULL)", await FilterAsync("ux_fix_codes_code"));

            // So does a backup written before the filter was recorded.
            var path = Path.Combine(directory, DataBackup.ManifestFile);
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            var backedUp = json["tables"]![0]!["definition"]!["indexes"]![0]!.AsObject();
            backedUp.Remove("nullFilterKnown");
            backedUp["nullableColumns"] = new System.Text.Json.Nodes.JsonArray();
            File.WriteAllText(path, json.ToJsonString());
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal(3L, (await Db.Query<FixCode>().CountAsync()).ValueOrThrow());
            Assert.Equal("([Code] IS NOT NULL)", await FilterAsync("ux_fix_codes_code"));

            // An index that lost its filter (an earlier restore, or created by hand) allows one row without a code only:
            // sync reports it and replaces it at the level that may drop an index.
            (await Db.ExecuteSqlAsync(SqlText.Raw("DELETE FROM dbo.fix_codes WHERE Id = 3; DROP INDEX ux_fix_codes_code ON dbo.fix_codes; CREATE UNIQUE INDEX ux_fix_codes_code ON dbo.fix_codes (Code)"))).ValueOrThrow();
            var unfiltered = Assert.Single((await Db.Provider.Introspector!.ReadTableAsync(Db, "fix_codes")).ValueOrThrow()!.Indexes);
            Assert.True(unfiltered.NullFilterKnown);
            Assert.Empty(unfiltered.NullableColumns);

            var safe = Assert.Single((await Db.Schema.SyncAsync<FixCode>(At(SchemaSyncLevel.Safe))).ValueOrThrow().Tables);
            Assert.Equal(TableSyncOutcome.Drift, safe.Outcome);
            var additive = Assert.Single((await Db.Schema.SyncAsync<FixCode>(At(SchemaSyncLevel.Additive))).ValueOrThrow().Tables);
            Assert.Equal(TableSyncOutcome.Altered, additive.Outcome);
            Assert.Equal("([Code] IS NOT NULL)", await FilterAsync("ux_fix_codes_code"));
            (await Db.Repository<FixCode>().InsertAsync(new FixCode { Id = 3, Code = null })).ValueOrThrow();
            Assert.True((await Db.Schema.PlanAsync<FixCode>()).ValueOrThrow().IsEmpty);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            (await Db.Admin.DropTableAsync<FixCode>()).ThrowIfFailure();
        }
    }

    [SkippableFact]
    public async Task A_unique_constraint_over_a_nullable_column_is_left_alone()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        (await Db.Admin.DropTableAsync<FixCode>()).ThrowIfFailure();
        var directory = TempDirectory();
        try
        {
            // DROP INDEX cannot replace a constraint's index, so its missing filter is not planned as a change.
            (await Db.ExecuteSqlAsync(SqlText.Raw("CREATE TABLE dbo.fix_codes (Id int NOT NULL PRIMARY KEY, Code nvarchar(20) NULL CONSTRAINT ux_fix_codes_code UNIQUE)"))).ValueOrThrow();
            var index = Assert.Single((await Db.Provider.Introspector!.ReadTableAsync(Db, "fix_codes")).ValueOrThrow()!.Indexes);
            Assert.False(index.NullFilterKnown);
            Assert.True((await Db.Schema.PlanAsync<FixCode>()).ValueOrThrow().IsEmpty);
            (await Db.Backup.BackupAsync(directory, ["fix_codes"])).ValueOrThrow();
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            var restored = (await Db.Provider.Introspector.ReadTableAsync(Db, "fix_codes")).ValueOrThrow()!;
            Assert.True(Assert.Single(restored.Indexes).UniqueConstraint);
            (await Db.ExecuteSqlAsync($"INSERT INTO dbo.fix_codes (Id, Code) VALUES (1, NULL)")).ValueOrThrow();
            Assert.True((await Db.ExecuteSqlAsync($"INSERT INTO dbo.fix_codes (Id, Code) VALUES (2, NULL)")).IsFailure);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            (await Db.Admin.DropTableAsync<FixCode>()).ThrowIfFailure();
        }
    }

    [SkippableFact]
    public async Task Json_columns_can_be_dropped_and_altered_and_keep_their_check_through_a_restore()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        (await Db.Admin.DropTableAsync<FixJson>()).ThrowIfFailure();
        var directory = TempDirectory();
        try
        {
            (await Db.Schema.SyncAsync<FixJson>(At(SchemaSyncLevel.Safe))).ValueOrThrow();
            (await Db.Repository<FixJson>().InsertAsync(new FixJson { Id = 1, Body = """{"a":1}""", Meta = """{"m":2}""" })).ValueOrThrow();
            Assert.Equal(2L, await ChecksAsync("fix_json"));

            // The ISJSON checks are part of a backup.
            (await Db.Backup.BackupAsync(directory, ["fix_json"])).ValueOrThrow();
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal(2L, await ChecksAsync("fix_json"));
            Assert.True((await Db.Repository<FixJson>().InsertAsync(new FixJson { Id = 2, Body = "not json" })).IsFailure);

            // Body is dropped; Meta becomes nullable with another collation and stays JSON.
            var changed = Assert.Single((await Db.Schema.SyncAsync<FixJsonChanged>(At(SchemaSyncLevel.Full))).ValueOrThrow().Tables);
            Assert.Equal(TableSyncOutcome.Altered, changed.Outcome);
            var table = (await Db.Provider.Introspector!.ReadTableAsync(Db, "fix_json")).ValueOrThrow()!;
            Assert.Null(table.Column("Body"));
            Assert.Equal((true, "Latin1_General_100_BIN2", true), (table.Column("Meta")!.Nullable, table.Column("Meta")!.Collation, table.Column("Meta")!.Json));
            Assert.Equal(1L, await ChecksAsync("fix_json"));
            Assert.True((await Db.ExecuteSqlAsync(SqlText.Raw("INSERT INTO dbo.fix_json (Id, Meta) VALUES (3, N'not json')"))).IsFailure);

            // Meta is no longer JSON: the type changes and the check goes.
            (await Db.Schema.SyncAsync<FixJsonPlain>(At(SchemaSyncLevel.Full))).ValueOrThrow();
            Assert.Equal(0L, await ChecksAsync("fix_json"));
            Assert.Equal("nvarchar(200)", (await Db.Provider.Introspector!.ReadTableAsync(Db, "fix_json")).ValueOrThrow()!.Column("Meta")!.StoreType);
            Assert.Equal("""{"m":2}""", (await Db.SqlScalarAsync<string>(SqlText.Raw("SELECT Meta FROM dbo.fix_json WHERE Id = 1"))).ValueOrThrow());
            Assert.True((await Db.Schema.PlanAsync<FixJsonPlain>()).ValueOrThrow().IsEmpty);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            (await Db.Admin.DropTableAsync<FixJson>()).ThrowIfFailure();
        }
    }
}
