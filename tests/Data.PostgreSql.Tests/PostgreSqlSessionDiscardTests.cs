using System.Data.Common;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.PostgreSql;
using CL.Data.Sql;
using CodeLogic.Core.Results;
using Npgsql;

namespace Data.PostgreSql.Tests;

/// <summary>
/// A session CL.Data gives up on (its reset failed) really leaves the pool: nothing of it reaches the next open. Every
/// database here has a one-connection pool without Npgsql's reset on close, so a session that stayed would be reused.
/// </summary>
[Collection("postgresql")]
public sealed class PostgreSqlSessionDiscardTests(PostgreSqlFixture fixture)
{
    private Database Open()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var config = new DataConnectionConfig
        {
            Provider = "postgresql", ConnectionString = fixture.Db.Config.ConnectionString, MinPoolSize = 0, MaxPoolSize = 1,
            PostgreSql = new PostgreSqlOptions { ConnectionReset = ConnectionResetMode.WhenDirty },
        };
        return Database.Create("pgdisc-" + Guid.NewGuid().ToString("N")[..8], PostgreSqlDataProvider.Instance, config).ValueOrThrow();
    }

    private static async Task<object?> Scalar(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private const string Setting = "SELECT current_setting('cl_data.discard_probe', true)";

    [SkippableFact]
    public async Task A_discarded_session_is_closed_instead_of_pooled()
    {
        await using var db = Open();
        var source = db.Primary.DataSource;

        // The pool hands the same session out again as long as nothing discards it.
        int first;
        await using (var connection = await source.OpenConnectionAsync()) first = (int)(await Scalar(connection, "SELECT pg_backend_pid()"))!;

        var dirty = await source.OpenConnectionAsync();
        Assert.Equal(first, (int)(await Scalar(dirty, "SELECT pg_backend_pid()"))!);
        await Scalar(dirty, "SELECT set_config('cl_data.discard_probe', 'leaked', false)");
        await Scalar(dirty, "LISTEN pgdisc_channel");
        await db.Provider.DiscardSessionAsync(dirty, db.Config, CancellationToken.None);
        await dirty.DisposeAsync();

        await using var next = await source.OpenConnectionAsync();
        Assert.NotEqual(first, (int)(await Scalar(next, "SELECT pg_backend_pid()"))!);
        Assert.NotEqual("leaked", await Scalar(next, Setting) as string);
        Assert.Equal(0L, await Scalar(next, "SELECT count(*) FROM pg_listening_channels()"));
        for (var i = 0; i < 50 && (long)(await Scalar(next, $"SELECT count(*) FROM pg_stat_activity WHERE pid = {first}"))! != 0; i++) await Task.Delay(100);
        Assert.Equal(0L, await Scalar(next, $"SELECT count(*) FROM pg_stat_activity WHERE pid = {first}"));
    }

    [SkippableFact]
    public async Task A_session_whose_reset_fails_does_not_reach_the_next_user()
    {
        await using var db = Open();
        var backend = (await db.SqlScalarAsync<int>(SqlText.Raw("SELECT pg_backend_pid()"))).ValueOrThrow();

        // User code changes the session and leaves a reader open: the reset batch cannot run on the busy connection.
        var handed = (await db.WithConnectionAsync(async (connection, _, ct) =>
        {
            await Scalar(connection, "SELECT set_config('cl_data.discard_probe', 'leaked', false)");
            var command = connection.CreateCommand();
            command.CommandText = "SELECT generate_series(1, 100000)";
            var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            return ((NpgsqlConnection)connection).ProcessID;
        })).ValueOrThrow();
        Assert.Equal(backend, handed);

        Assert.NotEqual("leaked", (await db.SqlScalarAsync<string>(SqlText.Raw(Setting))).ValueOrThrow());
        Assert.NotEqual(backend, (await db.SqlScalarAsync<int>(SqlText.Raw("SELECT pg_backend_pid()"))).ValueOrThrow());
    }
}
