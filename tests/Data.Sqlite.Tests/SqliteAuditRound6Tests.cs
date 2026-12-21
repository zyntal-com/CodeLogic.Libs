using CL.Data;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Routing;
using CL.Data.Schema;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

namespace Data.Sqlite.Tests;

[Table(Name = "r6_coll")]
public sealed class CollationDropped
{
    [Column(Primary = true)] public int Id { get; set; }
    public string? Other { get; set; }
}

[Table(Name = "r6_coll")]
public sealed class CollationRenamed
{
    [Column(Primary = true)] public int Id { get; set; }
    [Column(PreviousName = "Name")] public string? Title { get; set; }
    public string? Other { get; set; }
}

/// <summary>Columns with their own collation, configuration mistakes and stopped replicas.</summary>
public sealed class SqliteAuditRound6FileTests : IAsyncLifetime
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "cl-data-r6-" + Guid.NewGuid().ToString("N") + ".db");
    private Database _db = null!;

    public Task InitializeAsync()
    {
        _db = Database.Create("r6", SqliteDataProvider.Instance, new DataConnectionConfig { Provider = "sqlite", Database = _file }).ValueOrThrow();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_file); } catch (IOException) { }
    }

    private async Task<Result> Sync<T>(string columns)
    {
        (await _db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS r6_coll"))).ValueOrThrow();
        (await _db.ExecuteSqlAsync(SqlText.Raw($"CREATE TABLE r6_coll (Id INTEGER PRIMARY KEY NOT NULL, {columns})"))).ValueOrThrow();
        (await _db.ExecuteSqlAsync(SqlText.Raw("INSERT INTO r6_coll VALUES (1, 'Abc', 'x')"))).ValueOrThrow();
        var result = await _db.Schema.SyncAsync<T>(new SchemaSyncOptions { Level = SchemaSyncLevel.Full, Force = true });
        return result.IsSuccess ? Result.Success() : result.Error!;
    }

    [Fact]
    public async Task A_column_with_a_collation_is_dropped()
    {
        (await Sync<CollationDropped>("Name TEXT COLLATE NOCASE, Other TEXT")).ThrowIfFailure();
        Assert.Equal("x", Assert.Single((await _db.Query<CollationDropped>().ToListAsync()).ValueOrThrow()).Other);
        Assert.Equal(2L, (await _db.SqlScalarAsync<long>(SqlText.Raw("SELECT COUNT(*) FROM pragma_table_info('r6_coll')"))).ValueOrThrow());
    }

    [Fact]
    public async Task A_renamed_column_keeps_its_collation()
    {
        (await Sync<CollationRenamed>("Name TEXT COLLATE NOCASE, Other TEXT")).ThrowIfFailure();
        Assert.Equal(1L, (await _db.SqlScalarAsync<long>(SqlText.Raw("SELECT COUNT(*) FROM r6_coll WHERE Title = 'ABC'"))).ValueOrThrow());
    }

    [Fact]
    public async Task A_column_used_by_a_check_is_still_not_dropped() =>
        Assert.True((await Sync<CollationDropped>("Name TEXT CHECK (Name <> Other), Other TEXT")).IsFailure);

    [Theory]
    [InlineData("12:00:00", "1.00:00:00", -1)]
    [InlineData("10.00:00:00", "9.00:00:00", 1)]
    [InlineData("-01:00:00", "-02:00:00", 1)]
    [InlineData("00:00:00.0000001", "00:00:00", 1)]
    [InlineData("no duration", "-9.00:00:00", -1)]
    [InlineData("a", "a", 0)]
    public void Durations_are_compared_by_length(string left, string right, int expected) =>
        Assert.Equal(expected, Math.Sign(SqliteFunctions.Compare(left, right)));

    [Fact]
    public void Missing_settings_are_reported_not_thrown()
    {
        static bool Valid(DataConfig config) => config.Validate().IsValid;
        static DataConfig With(DataConnectionConfig connection) => new() { Connections = new() { ["Default"] = connection } };

        Assert.False(Valid(With(new DataConnectionConfig { Provider = null! })));
        Assert.False(Valid(With(new DataConnectionConfig { Provider = "sqlite", Database = "x", Replicas = [null!] })));
        Assert.False(Valid(With(new DataConnectionConfig { Provider = "sqlite", Database = "x", ConnectionLifetimeSeconds = -5 })));
        Assert.False(Valid(With(null!)));
        Assert.False(Valid(new DataConfig { DefaultConnection = null!, Connections = new() { ["Default"] = new() { Provider = "sqlite", Database = "x" } } }));
        Assert.True(Valid(With(new DataConnectionConfig { Provider = "sqlite", Database = "x", Replicas = null!, FailoverHosts = null!, WriterConnectionStrings = null! })));
    }

    [Theory]
    [InlineData(ReplicaProbe.Broken, false)]
    [InlineData(3_600_000L, true)]
    [InlineData(null, true)]
    public void A_stopped_replica_is_not_used_without_a_lag_limit(long? lag, bool usable)
    {
        var health = new NodeHealth("r1", IsPrimary: false, Reachable: true, CL.Common.Resilience.CircuitState.Closed, lag, TimeSpan.Zero, null);
        Assert.Equal(usable, health.IsUsable(0));
        Assert.Equal(usable, health.IsUsableFor(new DataConnectionConfig { MaxReplicaLagMs = 0 }));
    }
}
