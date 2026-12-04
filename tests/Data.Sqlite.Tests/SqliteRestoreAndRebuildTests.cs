using CL.Data;
using CL.Data.Backup;
using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Sqlite.Tests;

[Table(Name = "seq_items")]
public sealed class SeqItem
{
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    public string Name { get; set; } = "";
    public string? Extra { get; set; }
}

[Table(Name = "seq_items")]
public sealed class SeqItemWithoutExtra
{
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    public string Name { get; set; } = "";
}

[Table(Name = "ref_users")]
public sealed class RefUser
{
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    public string Name { get; set; } = "";
    public string? Legacy { get; set; }
}

[Table(Name = "ref_users")]
public sealed class RefUserWithoutLegacy
{
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    public string Name { get; set; } = "";
}

[Table(Name = "ref_orders")]
public sealed class RefOrder
{
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    [ForeignKey("ref_users", "Id", OnDelete = ForeignKeyAction.Cascade)] public long UserId { get; set; }
    [ForeignKey("ref_users", "Id", OnDelete = ForeignKeyAction.SetNull)] public long? ReviewerId { get; set; }
}

/// <summary>
/// SQLite's DROP TABLE deletes the table's rows first, which fires foreign-key actions in other tables and takes the
/// table's AUTOINCREMENT mark with it: restore and table rebuilds must do neither.
/// </summary>
[Collection("sqlite")]
public sealed class SqliteRestoreAndRebuildTests(SqliteFixture fixture)
{
    private Database Db => fixture.Db;

    private static SchemaSyncOptions At(SchemaSyncLevel level) => new() { Level = level, Force = true };

    private static string TempDirectory() => Path.Combine(Path.GetTempPath(), "cl-data-sqlite-" + Guid.NewGuid().ToString("N")[..8]);

    private async Task DropAsync(params string[] tables)
    {
        foreach (var table in tables) (await Db.Admin.DropTableAsync(table)).ThrowIfFailure();
    }

    private async Task<long?> SequenceAsync(string table) =>
        (await Db.SqlScalarAsync<long?>($"SELECT seq FROM sqlite_sequence WHERE name = {table}")).ValueOrThrow();

    private async Task<SeqItem> AddItemAsync(string name) => (await Db.Repository<SeqItem>().InsertAsync(new SeqItem { Name = name })).ValueOrThrow();

    [Fact]
    public async Task A_table_rebuild_keeps_the_autoincrement_mark()
    {
        await DropAsync("seq_items");
        try
        {
            (await Db.Schema.SyncAsync<SeqItem>(At(SchemaSyncLevel.Safe))).ValueOrThrow();
            foreach (var name in new[] { "a", "b", "c" }) await AddItemAsync(name);
            (await Db.ExecuteSqlAsync($"DELETE FROM seq_items WHERE Id = {3}")).ValueOrThrow();   // id 3 must never come back

            var report = (await Db.Schema.SyncAsync<SeqItemWithoutExtra>(At(SchemaSyncLevel.Full))).ValueOrThrow();   // dropping a column rebuilds
            Assert.Equal(TableSyncOutcome.Altered, Assert.Single(report.Tables).Outcome);
            Assert.Equal(3L, await SequenceAsync("seq_items"));
            Assert.Null(await SequenceAsync("seq_items__cl_rebuild"));
            Assert.Equal(4L, (await Db.Repository<SeqItemWithoutExtra>().InsertAsync(new SeqItemWithoutExtra { Name = "d" })).ValueOrThrow().Id);

            // An emptied table copies no rows, so the rebuilt table starts without a mark of its own.
            (await Db.ExecuteSqlAsync($"DELETE FROM seq_items")).ValueOrThrow();
            (await Db.Schema.SyncAsync<SeqItem>(At(SchemaSyncLevel.Safe))).ValueOrThrow();                 // adds Extra back
            (await Db.Schema.SyncAsync<SeqItemWithoutExtra>(At(SchemaSyncLevel.Full))).ValueOrThrow();    // rebuilds again
            Assert.Equal(5L, (await Db.Repository<SeqItemWithoutExtra>().InsertAsync(new SeqItemWithoutExtra { Name = "e" })).ValueOrThrow().Id);
        }
        finally
        {
            await DropAsync("seq_items");
        }
    }

    [Fact]
    public async Task Backup_and_restore_keep_the_autoincrement_mark_and_old_backups_still_restore()
    {
        await DropAsync("seq_items");
        var directory = TempDirectory();
        try
        {
            (await Db.Schema.SyncAsync<SeqItem>(At(SchemaSyncLevel.Safe))).ValueOrThrow();
            foreach (var name in new[] { "a", "b", "c" }) await AddItemAsync(name);
            (await Db.ExecuteSqlAsync($"DELETE FROM seq_items WHERE Id = {3}")).ValueOrThrow();

            var manifest = (await Db.Backup.BackupAsync(directory, ["seq_items"])).ValueOrThrow();
            Assert.Equal(3L, Assert.Single(manifest.Tables).IdentityHighWater);
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal(4L, (await AddItemAsync("d")).Id);

            // A backup written before the mark was recorded: the counter continues after the highest restored row.
            var path = Path.Combine(directory, DataBackup.ManifestFile);
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            Assert.True(json["tables"]![0]!.AsObject().Remove("identityHighWater"));
            File.WriteAllText(path, json.ToJsonString());
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal(2L, (await Db.Query<SeqItem>().CountAsync()).ValueOrThrow());
            Assert.Equal(3L, (await AddItemAsync("again")).Id);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            await DropAsync("seq_items");
        }
    }

    [Fact]
    public async Task Restoring_the_backup_a_destructive_sync_wrote_keeps_the_rows_of_referencing_tables()
    {
        await DropAsync("ref_orders", "ref_users");
        var root = TempDirectory();
        Db.Config.BackupDirectory = root;
        try
        {
            (await Db.Schema.SyncAsync<RefUser>(At(SchemaSyncLevel.Safe))).ValueOrThrow();
            (await Db.Schema.SyncAsync<RefOrder>(At(SchemaSyncLevel.Safe))).ValueOrThrow();
            var ann = (await Db.Repository<RefUser>().InsertAsync(new RefUser { Name = "ann", Legacy = "kept" })).ValueOrThrow();
            var bob = (await Db.Repository<RefUser>().InsertAsync(new RefUser { Name = "bob" })).ValueOrThrow();
            (await Db.Repository<RefOrder>().InsertAsync(new RefOrder { UserId = ann.Id, ReviewerId = bob.Id })).ValueOrThrow();
            (await Db.Repository<RefOrder>().InsertAsync(new RefOrder { UserId = bob.Id, ReviewerId = ann.Id })).ValueOrThrow();

            // Dropping a column at Full backs the one table up first.
            (await Db.Schema.SyncAsync<RefUserWithoutLegacy>(At(SchemaSyncLevel.Full))).ValueOrThrow();
            var folder = Assert.Single(Directory.GetDirectories(root));

            (await Db.Backup.RestoreAsync(folder)).ValueOrThrow();

            Assert.Equal("kept", (await Db.SqlScalarAsync<string>($"SELECT Legacy FROM ref_users WHERE Id = {ann.Id}")).ValueOrThrow());
            var orders = (await Db.Query<RefOrder>().OrderBy(o => o.Id).ToListAsync()).ValueOrThrow();
            Assert.Equal([(ann.Id, (long?)bob.Id), (bob.Id, (long?)ann.Id)], orders.Select(o => (o.UserId, o.ReviewerId)));   // neither cascaded nor nulled

            // Foreign keys are enforced again on the pooled connections afterwards.
            Assert.Equal(1L, (await Db.SqlScalarAsync<long>(SqlText.Raw("PRAGMA foreign_keys"))).ValueOrThrow());
            Assert.True((await Db.Repository<RefOrder>().InsertAsync(new RefOrder { UserId = 999 })).IsFailure);
        }
        finally
        {
            Db.Config.BackupDirectory = null;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            await DropAsync("ref_orders", "ref_users");
        }
    }
}
