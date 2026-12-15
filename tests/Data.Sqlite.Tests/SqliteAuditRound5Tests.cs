using CL.Data;
using CL.Data.Configuration;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

namespace Data.Sqlite.Tests;

[Table(Name = "r5_parent")]
public sealed class DeferredParent
{
    [Column(Primary = true)] public int Id { get; set; }
}

[Table(Name = "r5_child")]
public sealed class DeferredChild
{
    [Column(Primary = true)] public int Id { get; set; }
    public int ParentId { get; set; }
}

/// <summary>A unit of work after a commit the database refused, and a backup while another connection writes.</summary>
public sealed class SqliteAuditRound5FileTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cl-data-r5-" + Guid.NewGuid().ToString("N"));
    private Database _db = null!;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Create("r5", SqliteDataProvider.Instance, new DataConnectionConfig { Provider = "sqlite", Database = Path.Combine(_root, "r5.db") }).ValueOrThrow();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task A_refused_commit_leaves_the_unit_of_work_usable()
    {
        (await _db.ExecuteSqlAsync(SqlText.Raw("CREATE TABLE r5_parent (Id INTEGER PRIMARY KEY)"))).ValueOrThrow();
        (await _db.ExecuteSqlAsync(SqlText.Raw(
            "CREATE TABLE r5_child (Id INTEGER PRIMARY KEY, ParentId INTEGER NOT NULL REFERENCES r5_parent(Id) DEFERRABLE INITIALLY DEFERRED)"))).ValueOrThrow();
        var work = _db.CreateUnitOfWork();
        work.Add(new DeferredChild { Id = 1, ParentId = 9 }).ValueOrThrow();
        Assert.Equal(DataErrors.ForeignKeyViolationCode, (await work.SaveChangesAsync()).Error!.Code);

        (await _db.Repository<DeferredParent>().InsertAsync(new DeferredParent { Id = 9 })).ValueOrThrow();
        Assert.Equal(1, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.NotNull((await _db.Repository<DeferredChild>().GetByIdAsync(1)).ValueOrThrow());
    }

    [Fact]
    public async Task A_backup_does_not_take_the_writer_lock()
    {
        (await _db.ExecuteSqlAsync(SqlText.Raw("CREATE TABLE r5_parent (Id INTEGER PRIMARY KEY)"))).ValueOrThrow();
        await using var writer = (await _db.BeginTransactionAsync()).ValueOrThrow();
        (await writer.Db.ExecuteSqlAsync(SqlText.Raw("INSERT INTO r5_parent VALUES (1)"))).ValueOrThrow();
        var manifest = (await _db.Backup.BackupAsync(Path.Combine(_root, "backup"), ["r5_parent"])).ValueOrThrow();
        Assert.Equal(0, Assert.Single(manifest.Tables).Rows);
    }
}
