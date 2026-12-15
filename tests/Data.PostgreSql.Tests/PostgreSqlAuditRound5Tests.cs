using CL.Data;
using CL.Data.PostgreSql;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.PostgreSql.Tests;

[Table(Name = "r5_stamps")]
public sealed class Stamped
{
    [Column(Primary = true)] public int Id { get; set; }
    [PostgresColumn(Type = "timestamp")] public DateTime At { get; set; }
    [PostgresColumn(Type = "xml")] public string? Doc { get; set; }
}

/// <summary>Values of <c>timestamp</c> and <c>xml</c> columns, and quoted names in session rules.</summary>
[Collection("postgresql")]
public sealed class PostgreSqlAuditRound5LiveTests(PostgreSqlFixture fixture)
{
    [SkippableFact]
    public async Task Plain_timestamps_do_not_depend_on_the_sessions_time_zone()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS r5_stamps"))).ValueOrThrow();
        (await db.Schema.SyncAsync<Stamped>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
        var at = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);

        (await db.InTransactionAsync(async (tx, ct) =>
        {
            (await tx.Db.ExecuteSqlAsync(SqlText.Raw("SET LOCAL TIME ZONE 'Asia/Tokyo'"), ct)).ValueOrThrow();
            (await tx.Repository<Stamped>().InsertAsync(new Stamped { Id = 1, At = at, Doc = "<a>1</a>" }, ct)).ValueOrThrow();
            (await tx.Db.Bulk<Stamped>().InsertAsync([new Stamped { Id = 2, At = at, Doc = "<b/>" }], ct: ct)).ValueOrThrow();
            Assert.Equal(2L, (await tx.Query<Stamped>().Where(x => x.At == at).CountAsync(ct)).ValueOrThrow());
            return Result.Success();
        })).ThrowIfFailure();

        Assert.Equal(["2026-07-01 12:00:00", "2026-07-01 12:00:00"],
            (await db.SqlQueryAsync<string>(SqlText.Raw("SELECT \"At\"::text FROM r5_stamps ORDER BY \"Id\""))).ValueOrThrow());
        Assert.Equal(["<a>1</a>", "<b/>"], (await db.Query<Stamped>().OrderBy(x => x.Id).ToListAsync()).ValueOrThrow().Select(x => x.Doc));
    }

    [Theory]
    [InlineData("CREATE TABLE \"pg_temp\".t (id int)")]
    [InlineData("SELECT $_$ ' $_$; SET search_path = x")]
    [InlineData("SELECT 1 -- a\rSET search_path = x")]
    public void Hidden_session_changes_are_seen(string sql) => Assert.True(PostgreSqlDataProvider.Instance.MayChangeSession(sql));
}
