using CL.Data;
using CL.Data.Backup;
using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>A table other tables reference.</summary>
[Table(Name = "fix_users")]
public sealed class FixUser
{
    /// <summary>Identity.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Name.</summary>
    [Column(Size = 40)] public string Name { get; set; } = "";
}

/// <summary>References <see cref="FixUser"/> with a cascading key.</summary>
[Table(Name = "fix_orders")]
public sealed class FixOrder
{
    /// <summary>Identity.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>The user.</summary>
    [ForeignKey<FixUser>(nameof(FixUser.Id), OnDelete = ForeignKeyAction.Cascade)] public long UserId { get; set; }
    /// <summary>Item.</summary>
    [Column(Size = 40)] public string Item { get; set; } = "";
}

/// <summary>A table without relations.</summary>
[Table(Name = "fix_plain")]
public sealed class FixPlain
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Text.</summary>
    [Column(Size = 40)] public string Text { get; set; } = "";
}

/// <summary>JSON documents and a unique index over a nullable column.</summary>
[Table(Name = "fix_docs")]
public sealed class FixDoc
{
    /// <summary>Identity.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Optional unique code: any number of rows may have none.</summary>
    [Column(Size = 20)] [Index(Name = "ux_fix_docs_code", Unique = true)] public string? Code { get; set; }
    /// <summary>A JSON document.</summary>
    [Column(DataType = DataType.Json)] public string Body { get; set; } = "{}";
    /// <summary>An optional JSON document.</summary>
    [Column(DataType = DataType.Json)] public string? Extra { get; set; }
}

/// <summary>First shape of <c>fix_links</c>: an indexed foreign key.</summary>
[Table(Name = "fix_links")]
public sealed class FixLink
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>The user.</summary>
    [ForeignKey<FixUser>(nameof(FixUser.Id))] [Index(Name = "ix_fix_links_user")] public long UserId { get; set; }
    /// <summary>Text.</summary>
    [Column(Size = 40)] public string Text { get; set; } = "";
}

/// <summary><c>fix_links</c> after the foreign-key column was removed from the model.</summary>
[Table(Name = "fix_links")]
public sealed class FixLinkWithoutUser
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Text.</summary>
    [Column(Size = 40)] public string Text { get; set; } = "";
}

/// <summary><c>fix_links</c> after only the foreign key and the index were removed from the model.</summary>
[Table(Name = "fix_links")]
public sealed class FixLinkPlainUser
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>The user, no longer a key.</summary>
    public long UserId { get; set; }
    /// <summary>Text.</summary>
    [Column(Size = 40)] public string Text { get; set; } = "";
}

/// <summary><c>fix_plain</c> with columns added later: NOT NULL columns get implicit defaults, one declares its own.</summary>
[Table(Name = "fix_plain")]
public sealed class FixPlainGrown
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Text.</summary>
    [Column(Size = 40)] public string Text { get; set; } = "";
    /// <summary>Added NOT NULL string.</summary>
    [Column(Size = 20)] public string Tag { get; set; } = "";
    /// <summary>Added NOT NULL guid.</summary>
    public Guid Ref { get; set; }
    /// <summary>Added NOT NULL number.</summary>
    public int Rank { get; set; }
    /// <summary>Added NOT NULL timestamp.</summary>
    public DateTime Stamp { get; set; }
    /// <summary>Added with a declared string default.</summary>
    [Column(Size = 20, DefaultSql = "'it''s new'")] public string State { get; set; } = "";
}

/// <summary>
/// Regression suite for schema sync and backup/restore: restores that must not lose rows outside the backup, column types
/// and index shapes a restore has to keep, failures that must leave the tables as they were, and sync plans that drop a
/// foreign key together with its index and column.
/// </summary>
public abstract class SchemaFixesConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private static readonly string[] AllTables = ["fix_links", "fix_orders", "fix_docs", "fix_plain", "fix_users"];

    private static EntityMap Map<T>() => EntityAccessorRegistry.Get<T>().ValueOrThrow().Map;

    private static SchemaSyncOptions At(SchemaSyncLevel level, bool force = true) => new() { Level = level, Force = force };

    private static string TempDirectory() => Path.Combine(Path.GetTempPath(), "cl-data-fixes-" + Guid.NewGuid().ToString("N")[..8]);

    private async Task DropAllAsync()
    {
        foreach (var table in AllTables)
            (await Db.Admin.DropTableAsync(table)).ThrowIfFailure();
    }

    private async Task<long> CountAsync(string table) =>
        (await Db.SqlScalarAsync<long>($"SELECT COUNT(*) FROM {Sql.Identifier(table)}")).ValueOrThrow();

    private async Task<TableSchema?> ReadAsync(string table) => (await Db.Provider.Introspector!.ReadTableAsync(Db, table)).ValueOrThrow();

    private async Task SeedUsersAndOrdersAsync()
    {
        (await Db.Schema.SyncAsync([Map<FixUser>(), Map<FixOrder>(), Map<FixPlain>()], At(SchemaSyncLevel.Safe))).ValueOrThrow();
        foreach (var name in new[] { "ann", "bob" })
        {
            var user = (await Db.Repository<FixUser>().InsertAsync(new FixUser { Name = name })).ValueOrThrow();
            (await Db.Repository<FixOrder>().InsertAsync(new FixOrder { UserId = user.Id, Item = name + "'s order" })).ValueOrThrow();
        }
        (await Db.Repository<FixPlain>().InsertAsync(new FixPlain { Id = 1, Text = "plain" })).ValueOrThrow();
    }

    // ── Restore and tables outside the backup ───────────────────────────────

    [SkippableFact]
    public async Task Restoring_a_referenced_table_keeps_the_rows_that_reference_it()
    {
        RequireProvider();
        await DropAllAsync();
        await SeedUsersAndOrdersAsync();
        var directory = TempDirectory();
        try
        {
            // fix_orders references fix_users but is not in the backup.
            (await Db.Backup.BackupAsync(directory, ["fix_users", "fix_plain"])).ValueOrThrow();
            var restored = await Db.Backup.RestoreAsync(directory);

            // Whether the provider can restore under a referencing key or refuses, no row may be lost.
            Assert.Equal(2L, await CountAsync("fix_orders"));
            Assert.Equal(2L, await CountAsync("fix_users"));
            Assert.Equal(1L, await CountAsync("fix_plain"));
            Assert.Single((await ReadAsync("fix_orders"))!.ForeignKeys);
            if (Db.Provider.Name == "sqlite") restored.ValueOrThrow();   // foreign keys are off while it restores, then checked

            // The key still works afterwards.
            (await Db.ExecuteSqlAsync($"DELETE FROM {Sql.Identifier("fix_users")} WHERE {Sql.Identifier("Name")} = {"ann"}")).ValueOrThrow();
            Assert.Equal(1L, await CountAsync("fix_orders"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            await DropAllAsync();
        }
    }

    [SkippableFact]
    public async Task Restore_that_would_orphan_rows_outside_the_backup_changes_nothing()
    {
        RequireProvider();
        await DropAllAsync();
        await SeedUsersAndOrdersAsync();
        var directory = TempDirectory();
        try
        {
            (await Db.Backup.BackupAsync(directory, ["fix_users"])).ValueOrThrow();
            // A user and an order created after the backup: restoring fix_users alone would leave the order without its user.
            var late = (await Db.Repository<FixUser>().InsertAsync(new FixUser { Name = "cy" })).ValueOrThrow();
            (await Db.Repository<FixOrder>().InsertAsync(new FixOrder { UserId = late.Id, Item = "late" })).ValueOrThrow();

            var restored = await Db.Backup.RestoreAsync(directory);
            Assert.True(restored.IsFailure);
            Assert.Equal(3L, await CountAsync("fix_users"));
            Assert.Equal(3L, await CountAsync("fix_orders"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            await DropAllAsync();
        }
    }

    // ── Restore failures ────────────────────────────────────────────────────

    [SkippableFact]
    public async Task A_restore_that_cannot_finish_leaves_every_table_as_it_was()
    {
        RequireProvider();
        await DropAllAsync();
        await SeedUsersAndOrdersAsync();
        var directory = TempDirectory();
        try
        {
            var manifest = (await Db.Backup.BackupAsync(directory, ["fix_users", "fix_orders", "fix_plain"])).ValueOrThrow();
            BackupTestFiles.RemoveHashes(directory);   // the rows files are edited below, to reach the checks behind the hash
            (await Db.ExecuteSqlAsync($"UPDATE {Sql.Identifier("fix_plain")} SET {Sql.Identifier("Text")} = {"changed"}")).ValueOrThrow();
            var last = manifest.Tables[^1];
            var lastFile = Path.Combine(directory, last.File);
            var original = File.ReadAllLines(lastFile);

            async Task FailsWithoutDamageAsync()
            {
                var restored = await Db.Backup.RestoreAsync(directory);
                Assert.True(restored.IsFailure);
                Assert.Equal(2L, await CountAsync("fix_users"));
                Assert.Equal(2L, await CountAsync("fix_orders"));
                Assert.Equal("changed", (await Db.SqlScalarAsync<string>($"SELECT {Sql.Identifier("Text")} FROM {Sql.Identifier("fix_plain")}")).ValueOrThrow());
            }

            // A value of the wrong type in the last table's rows.
            var header = System.Text.Json.Nodes.JsonNode.Parse(original[0])!;
            var numberAt = header["types"]!.AsArray().Select(t => t!.GetValue<string>()).ToList().FindIndex(t => t is "i64" or "i32");
            var row = System.Text.Json.Nodes.JsonNode.Parse(original[1])!.AsArray();
            row[numberAt] = "not a number";
            File.WriteAllLines(lastFile, [original[0], row.ToJsonString(), .. original[2..]]);
            await FailsWithoutDamageAsync();

            // A rows file that names a column the table does not have.
            header["columns"]!.AsArray()[numberAt] = "NoSuchColumn";
            File.WriteAllLines(lastFile, [header.ToJsonString(), .. original[1..]]);
            await FailsWithoutDamageAsync();

            // A rows file that is gone.
            File.Delete(lastFile);
            await FailsWithoutDamageAsync();

            // A failure only the database can see (the same key twice): rolled back where DDL is transactional.
            if (Db.Provider.Ddl.TransactionalDdl)
            {
                File.WriteAllLines(lastFile, [.. original, original[1]]);
                await FailsWithoutDamageAsync();
            }

            File.WriteAllLines(lastFile, original);
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal("plain", (await Db.SqlScalarAsync<string>($"SELECT {Sql.Identifier("Text")} FROM {Sql.Identifier("fix_plain")}")).ValueOrThrow());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            await DropAllAsync();
        }
    }

    // ── Column types, defaults and index shapes ─────────────────────────────

    [SkippableFact]
    public async Task Restore_round_trips_json_columns_and_unique_indexes_over_nullable_columns()
    {
        RequireProvider();
        await DropAllAsync();
        (await Db.Schema.SyncAsync<FixDoc>(At(SchemaSyncLevel.Safe))).ValueOrThrow();
        var docs = Db.Repository<FixDoc>();
        (await docs.InsertAsync(new FixDoc { Code = "A", Body = """{"a":1}""", Extra = """["x","y"]""" })).ValueOrThrow();
        (await docs.InsertAsync(new FixDoc { Code = null, Body = """{"b":"it's"}""" })).ValueOrThrow();
        (await docs.InsertAsync(new FixDoc { Code = null, Body = "{}" })).ValueOrThrow();
        var directory = TempDirectory();
        try
        {
            (await Db.Backup.BackupAsync(directory, ["fix_docs"])).ValueOrThrow();
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();

            var rows = (await Db.Query<FixDoc>().OrderBy(d => d.Id).ToListAsync()).ValueOrThrow();
            Assert.Equal(["A", null, null], rows.Select(d => d.Code));
            static string Compact(string? json) => System.Text.Json.Nodes.JsonNode.Parse(json!)!.ToJsonString();
            Assert.Equal(new[] { """{"a":1}""", """{"b":"it's"}""", "{}" }.Select(Compact), rows.Select(d => Compact(d.Body)));
            Assert.Equal(Compact("""["x","y"]"""), Compact(rows[0].Extra));
            Assert.Null(rows[1].Extra);

            // The unique index still ignores rows without a code and still refuses a duplicate one.
            (await docs.InsertAsync(new FixDoc { Code = null })).ValueOrThrow();
            Assert.True((await docs.InsertAsync(new FixDoc { Code = "A" })).IsFailure);
            Assert.True((await Db.Schema.PlanAsync<FixDoc>()).ValueOrThrow().IsEmpty);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            await DropAllAsync();
        }
    }

    [SkippableFact]
    public async Task Restore_keeps_the_defaults_of_columns_added_by_sync()
    {
        RequireProvider();
        await DropAllAsync();
        (await Db.Schema.SyncAsync<FixPlain>(At(SchemaSyncLevel.Safe))).ValueOrThrow();
        (await Db.Repository<FixPlain>().InsertAsync(new FixPlain { Id = 1, Text = "first" })).ValueOrThrow();
        (await Db.Schema.SyncAsync<FixPlainGrown>(At(SchemaSyncLevel.Safe))).ValueOrThrow();   // existing rows take the defaults
        var before = (await ReadAsync("fix_plain"))!;
        var directory = TempDirectory();
        try
        {
            (await Db.Backup.BackupAsync(directory, ["fix_plain"])).ValueOrThrow();
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();

            var after = (await ReadAsync("fix_plain"))!;
            Assert.Equal(before.Columns.Select(c => (c.Name, c.StoreType, c.Nullable, c.DefaultSql)), after.Columns.Select(c => (c.Name, c.StoreType, c.Nullable, c.DefaultSql)));
            Assert.All(new[] { "Tag", "Ref", "Rank", "Stamp", "State" }, name => Assert.NotNull(after.Column(name)!.DefaultSql));
            // Read column by column: the implicit default of a Guid column is not a readable Guid on every provider.
            async Task<string?> ValueAsync(string column, int id) =>
                (await Db.SqlScalarAsync<string>($"SELECT {Sql.Identifier(column)} FROM {Sql.Identifier("fix_plain")} WHERE {Sql.Identifier("Id")} = {id}")).ValueOrThrow();
            Assert.Equal(("first", "", "it's new"), (await ValueAsync("Text", 1), await ValueAsync("Tag", 1), await ValueAsync("State", 1)));

            // The defaults still apply to rows written without those columns.
            (await Db.ExecuteSqlAsync($"INSERT INTO {Sql.Identifier("fix_plain")} ({Sql.Identifier("Id")}, {Sql.Identifier("Text")}) VALUES ({2}, {"second"})")).ValueOrThrow();
            Assert.Equal(("", "it's new"), (await ValueAsync("Tag", 2), await ValueAsync("State", 2)));
            Assert.Equal(0L, (await Db.SqlScalarAsync<long>($"SELECT {Sql.Identifier("Rank")} FROM {Sql.Identifier("fix_plain")} WHERE {Sql.Identifier("Id")} = {2}")).ValueOrThrow());
            Assert.True((await Db.Schema.PlanAsync<FixPlainGrown>()).ValueOrThrow().IsEmpty);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            await DropAllAsync();
        }
    }

    // ── Sync fingerprint ────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Restore_makes_the_next_sync_inspect_the_restored_tables()
    {
        RequireProvider();
        await DropAllAsync();
        (await Db.Schema.SyncAsync<FixPlain>(At(SchemaSyncLevel.Safe))).ValueOrThrow();
        (await Db.Repository<FixPlain>().InsertAsync(new FixPlain { Id = 1, Text = "first" })).ValueOrThrow();
        var directory = TempDirectory();
        try
        {
            (await Db.Backup.BackupAsync(directory, ["fix_plain"])).ValueOrThrow();
            (await Db.Schema.SyncAsync<FixPlainGrown>(At(SchemaSyncLevel.Safe))).ValueOrThrow();
            Assert.Equal(TableSyncOutcome.Unchanged, Assert.Single((await Db.Schema.SyncAsync<FixPlainGrown>(At(SchemaSyncLevel.Safe, force: false))).ValueOrThrow().Tables).Outcome);

            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();   // back to the shape without the added columns
            Assert.Null((await ReadAsync("fix_plain"))!.Column("Tag"));

            var synced = Assert.Single((await Db.Schema.SyncAsync<FixPlainGrown>(At(SchemaSyncLevel.Safe, force: false))).ValueOrThrow().Tables);
            Assert.Equal(TableSyncOutcome.Altered, synced.Outcome);
            Assert.NotNull((await ReadAsync("fix_plain"))!.Column("Tag"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            await DropAllAsync();
        }
    }

    // ── Dropping a foreign key with its index and column ────────────────────

    private async Task SeedLinksAsync()
    {
        (await Db.Schema.SyncAsync([Map<FixUser>(), Map<FixLink>()], At(SchemaSyncLevel.Safe))).ValueOrThrow();
        var user = (await Db.Repository<FixUser>().InsertAsync(new FixUser { Name = "ann" })).ValueOrThrow();
        (await Db.Repository<FixLink>().InsertAsync(new FixLink { Id = 1, UserId = user.Id, Text = "kept" })).ValueOrThrow();
        var links = (await ReadAsync("fix_links"))!;
        Assert.Single(links.ForeignKeys);
        Assert.Contains(links.Indexes, i => i.Columns.SequenceEqual(["UserId"]));
    }

    [SkippableFact]
    public async Task Full_sync_drops_an_indexed_foreign_key_column()
    {
        RequireProvider();
        await DropAllAsync();
        try
        {
            await SeedLinksAsync();
            var report = (await Db.Schema.SyncAsync<FixLinkWithoutUser>(At(SchemaSyncLevel.Full))).ValueOrThrow();
            Assert.Equal(TableSyncOutcome.Altered, Assert.Single(report.Tables).Outcome);

            var links = (await ReadAsync("fix_links"))!;
            Assert.Null(links.Column("UserId"));
            Assert.Empty(links.ForeignKeys);
            Assert.Empty(links.Indexes);
            Assert.Equal("kept", Assert.Single((await Db.Query<FixLinkWithoutUser>().ToListAsync()).ValueOrThrow()).Text);
            Assert.True((await Db.Schema.PlanAsync<FixLinkWithoutUser>()).ValueOrThrow().IsEmpty);
        }
        finally
        {
            await DropAllAsync();
        }
    }

    [SkippableFact]
    public async Task Removing_a_foreign_key_and_its_index_from_the_model_removes_both_or_reports_drift()
    {
        RequireProvider();
        await DropAllAsync();
        try
        {
            await SeedLinksAsync();

            // Safe may drop neither: both are reported, and the table is not recorded as synced.
            var safe = Assert.Single((await Db.Schema.SyncAsync<FixLinkPlainUser>(At(SchemaSyncLevel.Safe))).ValueOrThrow().Tables);
            Assert.Equal(TableSyncOutcome.Drift, safe.Outcome);
            Assert.Contains(safe.Pending, p => p.StartsWith("drop foreign key", StringComparison.Ordinal));
            Assert.Contains(safe.Pending, p => p.StartsWith("drop index", StringComparison.Ordinal));

            var additive = Assert.Single((await Db.Schema.SyncAsync<FixLinkPlainUser>(At(SchemaSyncLevel.Additive, force: false))).ValueOrThrow().Tables);
            Assert.Equal(TableSyncOutcome.Altered, additive.Outcome);
            var links = (await ReadAsync("fix_links"))!;
            Assert.NotNull(links.Column("UserId"));
            Assert.Empty(links.ForeignKeys);
            Assert.Empty(links.Indexes);
            Assert.True((await Db.Schema.PlanAsync<FixLinkPlainUser>()).ValueOrThrow().IsEmpty);
        }
        finally
        {
            await DropAllAsync();
        }
    }
}
