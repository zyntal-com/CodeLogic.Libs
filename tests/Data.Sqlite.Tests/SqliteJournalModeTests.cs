using System.Data.Common;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;
using Microsoft.Data.Sqlite;

namespace Data.Sqlite.Tests;

/// <summary>
/// Every pooled native connection runs in the configured journal mode. Only WAL is stored in the database file; TRUNCATE and
/// MEMORY (like PERSIST and OFF) last as long as the connection that set them.
/// </summary>
public sealed class SqliteJournalModeTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"cl-data-journal-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm", _path + "-journal" })
            if (File.Exists(f)) File.Delete(f);
    }

    private Database Open(SqliteJournalMode mode) =>
        Database.Create("journal-" + Guid.NewGuid().ToString("N")[..8], SqliteDataProvider.Instance,
            new DataConnectionConfig { Provider = "sqlite", Database = _path, Sqlite = new SqliteOptions { JournalMode = mode } }).ValueOrThrow();

    private static string Journal(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode";
        return (string)command.ExecuteScalar()!;
    }

    private static async Task<string?> Journal(Database db) =>
        (await db.SqlScalarAsync<string>(SqlText.Raw("SELECT * FROM pragma_journal_mode"))).ValueOrThrow();

    /// <summary>What SQLite itself does, which the provider relies on.</summary>
    [Theory]
    [InlineData("WAL", "wal")]
    [InlineData("TRUNCATE", "delete")]
    [InlineData("PERSIST", "delete")]
    [InlineData("MEMORY", "delete")]
    [InlineData("OFF", "delete")]
    public void Only_wal_outlives_the_connection_that_set_it(string mode, string onTheNextConnection)
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString();
        using (var first = new SqliteConnection(connectionString))
        {
            first.Open();
            using var command = first.CreateCommand();
            command.CommandText = $"PRAGMA journal_mode={mode}";
            Assert.Equal(mode.ToLowerInvariant(), (string)command.ExecuteScalar()!);
            command.CommandText = "CREATE TABLE example (value INTEGER)";
            command.ExecuteNonQuery();

            // Another connection, while the first is still open, does not see a per-connection mode either.
            using var concurrent = new SqliteConnection(connectionString);
            concurrent.Open();
            Assert.Equal(onTheNextConnection, Journal(concurrent));
        }
        using var next = new SqliteConnection(connectionString);
        next.Open();
        Assert.Equal(onTheNextConnection, Journal(next));
    }

    [Theory]
    [InlineData(SqliteJournalMode.Wal, "wal")]
    [InlineData(SqliteJournalMode.Delete, "delete")]
    [InlineData(SqliteJournalMode.Truncate, "truncate")]
    [InlineData(SqliteJournalMode.Memory, "memory")]
    public async Task Every_pooled_connection_runs_in_the_configured_mode(SqliteJournalMode mode, string expected)
    {
        await using var db = Open(mode);
        // Three native connections in use at the same time.
        var modes = (await db.WithConnectionAsync(async (first, _, _) =>
            (await db.WithConnectionAsync(async (second, _, _) =>
                (await db.WithConnectionAsync((third, _, _) =>
                {
                    Assert.NotSame(((SqliteConnection)first).Handle, ((SqliteConnection)second).Handle);
                    Assert.NotSame(((SqliteConnection)second).Handle, ((SqliteConnection)third).Handle);
                    return ValueTask.FromResult<string[]>([Journal(first), Journal(second), Journal(third)]);
                })).ValueOrThrow())).ValueOrThrow())).ValueOrThrow();
        Assert.Equal([expected, expected, expected], modes);
    }

    [Theory]
    [InlineData(SqliteJournalMode.Wal, "wal")]
    [InlineData(SqliteJournalMode.Delete, "delete")]
    [InlineData(SqliteJournalMode.Truncate, "truncate")]
    [InlineData(SqliteJournalMode.Memory, "memory")]
    public async Task The_mode_holds_after_a_dirty_reset_retired_the_pool(SqliteJournalMode mode, string expected)
    {
        await using var db = Open(mode);
        Assert.Equal(expected, await Journal(db));
        for (var i = 0; i < 3; i++)
        {
            // A raw PRAGMA marks the connection dirty: the provider retires the pool, the next open is a new native connection.
            (await db.ExecuteSqlAsync(SqlText.Raw("PRAGMA cache_size = 100"))).ValueOrThrow();
            Assert.Equal(expected, await Journal(db));
        }
    }

    [Fact]
    public async Task A_per_connection_mode_takes_a_wal_file_out_of_wal_mode()
    {
        await using (var wal = Open(SqliteJournalMode.Wal)) Assert.Equal("wal", await Journal(wal));
        SqliteConnection.ClearAllPools();
        await using var memory = Open(SqliteJournalMode.Memory);
        Assert.Equal("memory", await Journal(memory));
        (await memory.ExecuteSqlAsync(SqlText.Raw("PRAGMA cache_size = 100"))).ValueOrThrow();
        Assert.Equal("memory", await Journal(memory));
    }
}
