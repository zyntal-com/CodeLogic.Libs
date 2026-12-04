using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Providers;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;
using Microsoft.Data.Sqlite;

namespace Data.Sqlite.Tests;

/// <summary>
/// <c>readOnly</c> and <c>createFile</c> apply wherever the file is named (<c>database</c> or the connection string). A
/// <c>Mode</c> written in the connection string wins over the option defaults, but never over <c>readOnly: true</c>.
/// </summary>
public sealed class SqliteOpenModeTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"cl-data-mode-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }

    private static SqliteOpenMode Mode(DataConnectionConfig config) =>
        new SqliteConnectionStringBuilder(SqliteDataProvider.Instance.BuildConnectionString(config, NodeEndpoint.Primary(config)).ValueOrThrow()).Mode;

    private DataConnectionConfig InConnectionString(SqliteOptions? options = null, string extra = "") =>
        new() { Provider = "sqlite", ConnectionString = $"Data Source={_path}{extra}", Sqlite = options };

    private DataConnectionConfig InDatabase(SqliteOptions? options = null, string? connectionString = null) =>
        new() { Provider = "sqlite", Database = _path, ConnectionString = connectionString, Sqlite = options };

    [Fact]
    public void Options_apply_to_a_file_named_in_the_connection_string()
    {
        Assert.Equal(SqliteOpenMode.ReadWriteCreate, Mode(InConnectionString()));
        Assert.Equal(SqliteOpenMode.ReadOnly, Mode(InConnectionString(new SqliteOptions { ReadOnly = true })));
        Assert.Equal(SqliteOpenMode.ReadWrite, Mode(InConnectionString(new SqliteOptions { CreateFile = false })));
        Assert.Equal(SqliteOpenMode.ReadOnly, Mode(InConnectionString(new SqliteOptions { ReadOnly = true, CreateFile = false })));
    }

    [Theory]
    [InlineData("ReadOnly", SqliteOpenMode.ReadOnly)]
    [InlineData("ReadWrite", SqliteOpenMode.ReadWrite)]
    [InlineData("ReadWriteCreate", SqliteOpenMode.ReadWriteCreate)]
    public void A_written_mode_wins_over_the_option_defaults_but_not_over_read_only(string written, SqliteOpenMode expected)
    {
        Assert.Equal(expected, Mode(InConnectionString(extra: ";Mode=" + written)));
        Assert.Equal(expected, Mode(InConnectionString(new SqliteOptions { CreateFile = false }, ";Mode=" + written)));
        Assert.Equal(expected, Mode(InDatabase(connectionString: "Mode=" + written)));
        Assert.Equal(SqliteOpenMode.ReadOnly, Mode(InConnectionString(new SqliteOptions { ReadOnly = true }, ";Mode=" + written)));
        Assert.Equal(SqliteOpenMode.ReadOnly, Mode(InDatabase(new SqliteOptions { ReadOnly = true }, "Mode=" + written)));
    }

    [Fact]
    public void Options_still_apply_to_a_file_named_in_database()
    {
        Assert.Equal(SqliteOpenMode.ReadWriteCreate, Mode(InDatabase()));
        Assert.Equal(SqliteOpenMode.ReadOnly, Mode(InDatabase(new SqliteOptions { ReadOnly = true })));
        Assert.Equal(SqliteOpenMode.ReadWrite, Mode(InDatabase(new SqliteOptions { CreateFile = false })));
    }

    [Fact]
    public void Memory_databases_are_left_alone()
    {
        var named = new DataConnectionConfig
        {
            Provider = "sqlite", ConnectionString = "Data Source=cl-mode-memory;Mode=Memory;Cache=Shared", Sqlite = new SqliteOptions { ReadOnly = true },
        };
        Assert.Equal(SqliteOpenMode.Memory, Mode(named));
        Assert.Equal(SqliteOpenMode.Memory, Mode(new DataConnectionConfig { Provider = "sqlite", ConnectionString = "Data Source=:memory:" }));
    }

    [Fact]
    public async Task A_read_only_connection_string_database_cannot_be_written()
    {
        await using (var writable = Database.Create("mode-rw", SqliteDataProvider.Instance, InConnectionString()).ValueOrThrow())
            (await writable.ExecuteSqlAsync(SqlText.Raw("CREATE TABLE example (value INTEGER)"))).ValueOrThrow();

        await using var db = Database.Create("mode-ro", SqliteDataProvider.Instance, InConnectionString(new SqliteOptions { ReadOnly = true })).ValueOrThrow();
        Assert.Equal(0, (await db.SqlScalarAsync<long>(SqlText.Raw("SELECT count(*) FROM example"))).ValueOrThrow());
        var write = await db.ExecuteSqlAsync(SqlText.Raw("INSERT INTO example VALUES (1)"));
        Assert.True(write.IsFailure);
        Assert.Equal(CL.Data.Errors.DataErrors.AccessDeniedCode, write.Error!.Code);
    }

    [Fact]
    public async Task Create_file_false_does_not_create_a_file_named_in_the_connection_string()
    {
        await using var db = Database.Create("mode-nocreate", SqliteDataProvider.Instance, InConnectionString(new SqliteOptions { CreateFile = false })).ValueOrThrow();
        Assert.True((await db.SqlScalarAsync<long>(SqlText.Raw("SELECT 1"))).IsFailure);
        Assert.False(File.Exists(_path));
    }
}
