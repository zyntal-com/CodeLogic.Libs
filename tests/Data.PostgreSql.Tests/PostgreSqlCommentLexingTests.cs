using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.PostgreSql;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.PostgreSql.Tests;

/// <summary>The session classifier nests block comments the way PostgreSQL does.</summary>
[Collection("postgresql")]
public sealed class PostgreSqlCommentLexingTests(PostgreSqlFixture fixture)
{
    private const string HiddenLock = "SELECT 1 /* /* */ ' */ , pg_advisory_lock(918273) --'";

    [Theory]
    [InlineData(HiddenLock)]
    [InlineData("SELECT 1 /* a /* b */ c */ , pg_advisory_lock(1)")]
    [InlineData("SELECT 1 /* a /* b */ , set_config('x.y', '1', false)")]   // not closed
    public void May_change_the_session(string sql) => Assert.True(PostgreSqlDataProvider.Instance.MayChangeSession(sql));

    [Theory]
    [InlineData("SELECT 1 /* pg_advisory_lock(1) */")]
    [InlineData("SELECT 1 /* a /* pg_advisory_lock(1) */ set_config('x.y', '1', false) */")]
    [InlineData("SELECT '/*' AS open_in_a_literal")]
    public void Neutral(string sql) => Assert.False(PostgreSqlDataProvider.Instance.MayChangeSession(sql));

    [SkippableFact]
    public async Task A_lock_taken_behind_a_nested_comment_is_released_before_the_next_user()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var config = new DataConnectionConfig
        {
            Provider = "postgresql", ConnectionString = fixture.Db.Config.ConnectionString, MinPoolSize = 0, MaxPoolSize = 1,
            PostgreSql = new PostgreSqlOptions { ConnectionReset = ConnectionResetMode.WhenDirty },
        };
        await using var db = Database.Create("pglex-" + Guid.NewGuid().ToString("N")[..8], PostgreSqlDataProvider.Instance, config).ValueOrThrow();

        // The server really takes the lock: everything after the nested comment is code.
        (await db.SqlReadAsync(SqlText.Raw(HiddenLock), static _ => 0, SqlIntent.SideEffect)).ValueOrThrow();
        Assert.Equal(0L, (await db.SqlScalarAsync<long>(SqlText.Raw(
            "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND objid = 918273 AND pid = pg_backend_pid()"))).ValueOrThrow());
        Assert.Equal(0L, (await fixture.Db.SqlScalarAsync<long>(SqlText.Raw(
            "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND objid = 918273"))).ValueOrThrow());
    }
}
