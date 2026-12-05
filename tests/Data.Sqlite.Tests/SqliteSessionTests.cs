using System.Diagnostics.Metrics;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;
using Data.Conformance;
using Microsoft.Data.Sqlite;

namespace Data.Sqlite.Tests;

/// <summary>
/// The connection pragmas (<c>foreign_keys</c>, <c>synchronous</c>, <c>busy_timeout</c>) are applied once per pooled native
/// connection, not on every open, and still never leak: whatever may have changed them makes the next open apply them again.
/// The tests read a pragma through its table-valued function (<c>SELECT * FROM pragma_x</c>), a plain query that does not
/// itself count as changing the session.
/// </summary>
public sealed class SqliteSessionTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"cl-data-session-{Guid.NewGuid():N}.db");

    private Database Open(SqliteOptions? options = null) =>
        Database.Create("session-" + Guid.NewGuid().ToString("N")[..8], SqliteDataProvider.Instance,
            new DataConnectionConfig { Provider = "sqlite", Database = _path, Sqlite = options ?? new SqliteOptions() }).ValueOrThrow();

    private static async Task<long> Pragma(Database db, string name) =>
        (await db.SqlScalarAsync<long>(SqlText.Raw($"SELECT * FROM pragma_{name}"))).ValueOrThrow();

    private static async Task Exec(Database db, string sql) => (await db.ExecuteSqlAsync(SqlText.Raw(sql))).ValueOrThrow();

    /// <summary>Counts the connections of one database that were marked to get their pragmas again.</summary>
    private sealed class ResetCounter : IDisposable
    {
        private readonly MeterListener _listener = new();
        private long _count;

        public ResetCounter(Database db)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name == "cl.data.session.resets") listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            {
                foreach (var tag in tags)
                    if (tag.Key == "db.namespace" && Equals(tag.Value, db.Name)) Interlocked.Add(ref _count, value);
            });
            _listener.Start();
        }

        public long Count => Interlocked.Read(ref _count);

        public void Dispose() => _listener.Dispose();
    }

    [Fact]
    public void Invalid_database_paths_are_configuration_errors()
    {
        var result = Database.Create("invalid-path", SqliteDataProvider.Instance, new DataConnectionConfig
        {
            Provider = "sqlite", Database = "invalid\0name.db",
        });
        Assert.Equal(CL.Data.Errors.DataErrors.ValidationCode, result.Error!.Code);
    }

    [Fact]
    public void Driver_errors_keep_the_classification_and_numeric_code()
    {
        var classified = SqliteDataProvider.Instance.Errors.Classify(new SqliteException("driver detail", 19, 2067));
        Assert.Equal(CL.Data.Errors.DataErrors.DuplicateKeyCode, classified.Error.Code);
        Assert.Equal("SQLite error 2067.", classified.Error.Details);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Driver_messages_are_included_only_when_configured(bool includeSensitiveDetails)
    {
        await using var db = Database.Create("diagnostics", SqliteDataProvider.Instance, new DataConnectionConfig
        {
            Provider = "sqlite", Database = ":memory:", IncludeSensitiveErrorDetails = includeSensitiveDetails,
        }).ValueOrThrow();
        var result = await db.SqlScalarAsync<long>(SqlText.Raw("SELECT count(*) FROM missing_table"));
        Assert.True(result.IsFailure);
        Assert.Equal(includeSensitiveDetails, result.Error!.Details!.Contains("no such table", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("missing_table", result.Error.Message);
    }

    [Theory]
    [InlineData("SELECT temp FROM weather", false)]
    [InlineData("SELECT \"temp\" FROM weather", false)]
    [InlineData("CREATE TABLE weather (temp INTEGER)", false)]
    [InlineData("CREATE TABLE \"temp\" (value INTEGER)", false)]
    [InlineData("CREATE TEMP TABLE scratch (value INTEGER)", true)]
    [InlineData("CREATE TEMPORARY VIEW scratch AS SELECT 1", true)]
    [InlineData("CREATE TABLE IF NOT EXISTS temp.scratch (value INTEGER)", true)]
    public void Temp_identifiers_only_mark_actual_temporary_creation(string sql, bool dirty) =>
        Assert.Equal(dirty, SqliteDataProvider.Instance.MayChangeSession(sql));

    [Fact]
    public async Task Pragmas_hold_across_pooled_uses_without_being_applied_again()
    {
        await using var db = Open(new SqliteOptions { ForeignKeys = true, BusyTimeoutMs = 4321, Synchronous = SqliteSynchronous.Full });
        using var resets = new ResetCounter(db);
        (await db.Schema.SyncAsync<Product>()).ValueOrThrow();
        var before = resets.Count;   // schema sync switches foreign keys off and on again: its connection is refreshed

        var repo = db.Repository<Product>();
        var row = (await repo.InsertAsync(new Product { Sku = "S-1", Name = "one", Price = 1, Stock = 1 })).ValueOrThrow();
        for (var i = 0; i < 5; i++)
        {
            Assert.NotNull((await repo.GetByIdAsync(row.Id)).ValueOrThrow());
            Assert.Equal(1, (await db.Query<Product>().Where(p => p.Stock == 1).CountAsync()).ValueOrThrow());
            Assert.Equal(1, await Pragma(db, "foreign_keys"));
            Assert.Equal(4321, await Pragma(db, "busy_timeout"));
            Assert.Equal(2, await Pragma(db, "synchronous"));   // FULL
        }
        row.Name = "renamed";
        (await repo.UpdateAsync(row)).ValueOrThrow();

        Assert.Equal(before, resets.Count);   // generated statements and plain queries never mark a connection
    }

    [Fact]
    public async Task A_changed_pragma_never_reaches_the_next_command()
    {
        await using var db = Open(new SqliteOptions { ForeignKeys = true, BusyTimeoutMs = 4321 });
        using var resets = new ResetCounter(db);

        await Exec(db, "PRAGMA foreign_keys=OFF");
        Assert.Equal(1, await Pragma(db, "foreign_keys"));
        await Exec(db, "PRAGMA busy_timeout=1");
        Assert.Equal(4321, await Pragma(db, "busy_timeout"));
        Assert.Equal(2, resets.Count);

        // User code with the raw connection.
        (await db.WithConnectionAsync(async (connection, _, token) =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys=OFF; PRAGMA busy_timeout=2";
            return await command.ExecuteNonQueryAsync(token);
        })).ValueOrThrow();
        Assert.Equal(1, await Pragma(db, "foreign_keys"));
        Assert.Equal(4321, await Pragma(db, "busy_timeout"));
        Assert.Equal(3, resets.Count);

        // Inside a transaction the change lasts until the transaction's connection goes back to the pool.
        var tx = (await db.BeginTransactionAsync()).ValueOrThrow();
        await using (tx)
        {
            (await tx.Db.ExecuteSqlAsync(SqlText.Raw("PRAGMA busy_timeout=3"))).ValueOrThrow();
            (await tx.CommitAsync()).ThrowIfFailure();
        }
        Assert.Equal(4321, await Pragma(db, "busy_timeout"));
    }

    [Fact]
    public async Task Databases_sharing_a_file_keep_their_own_pragmas()
    {
        // Same connection string, so both use the driver's one pool and take turns on the same native connection.
        await using var strict = Open(new SqliteOptions { ForeignKeys = true, BusyTimeoutMs = 1111 });
        await using var loose = Open(new SqliteOptions { ForeignKeys = false, BusyTimeoutMs = 2222 });
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(1111, await Pragma(strict, "busy_timeout"));
            Assert.Equal(1, await Pragma(strict, "foreign_keys"));
            Assert.Equal(2222, await Pragma(loose, "busy_timeout"));
            Assert.Equal(0, await Pragma(loose, "foreign_keys"));
        }
    }

    [Fact]
    public async Task A_new_data_source_applies_its_journal_mode_on_a_previously_initialized_connection()
    {
        await using var wal = Open(new SqliteOptions { JournalMode = SqliteJournalMode.Wal });
        Assert.Equal("wal", (await wal.SqlScalarAsync<string>(SqlText.Raw("SELECT * FROM pragma_journal_mode"))).ValueOrThrow());
        await using var rollback = Open(new SqliteOptions { JournalMode = SqliteJournalMode.Delete });
        Assert.Equal("delete", (await rollback.SqlScalarAsync<string>(SqlText.Raw("SELECT * FROM pragma_journal_mode"))).ValueOrThrow());
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=cl-memory-session;Mode=Memory;Cache=Shared")]
    public async Task Memory_connection_strings_keep_the_database_between_unpooled_opens(string connectionString)
    {
        await using var db = Database.Create("memory-session", SqliteDataProvider.Instance, new DataConnectionConfig
        {
            Provider = "sqlite", ConnectionString = connectionString, Pooling = false,
        }).ValueOrThrow();
        await Exec(db, "CREATE TABLE example (value INTEGER)");
        await Exec(db, "INSERT INTO example VALUES (42)");
        Assert.Equal(42, (await db.SqlScalarAsync<long>(SqlText.Raw("SELECT value FROM example"))).ValueOrThrow());
    }

    [Fact]
    public async Task Unpooled_connections_get_their_pragmas_on_every_open()
    {
        await using var db = Database.Create("session-unpooled", SqliteDataProvider.Instance, new DataConnectionConfig
        {
            Provider = "sqlite", Database = _path, Pooling = false, Sqlite = new SqliteOptions { BusyTimeoutMs = 3333 },
        }).ValueOrThrow();
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(3333, await Pragma(db, "busy_timeout"));
            Assert.Equal(1, await Pragma(db, "foreign_keys"));
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try { File.Delete(file); }
            catch (IOException) { /* another test's pool still holds it; the temp folder is cleaned by the system */ }
        }
    }
}
