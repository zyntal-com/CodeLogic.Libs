using CL.Data;
using CL.Data.Schema;
using CodeLogic.Core.Results;

namespace Data.SqlServer.Tests;

[Table(Name = "legacy_datetime")]
public partial class LegacyDatetime
{
    [Column(Primary = true)] public int Id { get; set; }
    [SqlServerColumn(Type = "datetime")] public DateTime At { get; set; }
}

/// <summary>A <c>datetime</c> column holds steps of 1/300 second; a value read from it must find its row again.</summary>
[Collection("sqlserver")]
public sealed class SqlServerDatetimeFilterTests(SqlServerFixture fixture)
{
    [SkippableFact]
    public async Task A_value_read_from_a_datetime_column_finds_its_row()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.Admin.DropTableAsync<LegacyDatetime>()).ThrowIfFailure();
        (await db.Schema.SyncAsync<LegacyDatetime>(new SchemaSyncOptions { Force = true })).ValueOrThrow();
        var start = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        (await db.Repository<LegacyDatetime>().InsertManyAsync(Enumerable.Range(0, 10).Select(i => new LegacyDatetime { Id = i, At = start.AddMilliseconds(i) }))).ValueOrThrow();

        foreach (var row in (await db.Query<LegacyDatetime>().ToListAsync()).ValueOrThrow())
        {
            var at = row.At;
            DateTime[] list = [at];
            Assert.Contains((await db.Query<LegacyDatetime>().Where(r => r.At == at).ToListAsync()).ValueOrThrow(), r => r.Id == row.Id);
            Assert.Contains((await db.Query<LegacyDatetime>().Where(r => list.Contains(r.At)).ToListAsync()).ValueOrThrow(), r => r.Id == row.Id);
            Assert.DoesNotContain((await db.Query<LegacyDatetime>().Where(r => r.At > at).ToListAsync()).ValueOrThrow(), r => r.Id == row.Id);
        }
    }
}
