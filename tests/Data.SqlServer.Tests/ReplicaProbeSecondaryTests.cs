using System.Data;
using CL.Data.Routing;
using CL.Data.SqlServer;

namespace Data.SqlServer.Tests;

/// <summary>
/// Replica lag read on the secondary itself, where <c>secondary_lag_seconds</c> (calculated on the primary) can be NULL:
/// canned rows of <c>sys.dm_hadr_database_replica_states</c>.
/// </summary>
public sealed class ReplicaProbeSecondaryTests
{
    private static async Task<long?> Lag(object lagSeconds, string state, bool suspended = false, bool primary = false,
        object? redoQueueKb = null, object? redoRateKbPerSecond = null)
    {
        var table = new DataTable();
        (string Name, object Value)[] columns =
        [
            ("secondary_lag_seconds", lagSeconds), ("synchronization_state_desc", state), ("is_suspended", suspended),
            ("is_primary_replica", primary), ("redo_queue_size", redoQueueKb ?? DBNull.Value), ("redo_rate", redoRateKbPerSecond ?? DBNull.Value),
        ];
        foreach (var (name, value) in columns) table.Columns.Add(name, value is DBNull ? typeof(object) : value.GetType());
        table.Rows.Add(columns.Select(c => c.Value).ToArray());
        using var reader = table.CreateDataReader();
        Assert.True(await reader.ReadAsync());
        return await new SqlServerReplicaProbe().ReadLagMsAsync(reader, CancellationToken.None);
    }

    [Fact]
    public void The_query_reads_the_columns_a_secondary_populates()
    {
        var sql = new SqlServerReplicaProbe().Sql;
        foreach (var column in new[] { "secondary_lag_seconds", "synchronization_state_desc", "is_suspended", "is_primary_replica", "redo_queue_size", "redo_rate" })
            Assert.Contains(column, sql, StringComparison.Ordinal);
        Assert.Contains("is_local = 1 AND database_id = DB_ID()", sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reported_lag_is_used_as_it_is() =>
        Assert.Equal(3000L, await Lag(3L, "SYNCHRONIZING", redoQueueKb: 900_000L, redoRateKbPerSecond: 10L));

    [Fact]
    public async Task Without_a_reported_lag_an_empty_redo_queue_is_caught_up() =>
        Assert.Equal(0L, await Lag(DBNull.Value, "SYNCHRONIZED", redoQueueKb: 0L, redoRateKbPerSecond: 5000L));

    [Fact]
    public async Task Without_a_reported_lag_the_redo_queue_gives_the_lag() =>
        Assert.Equal(30_000L, await Lag(DBNull.Value, "SYNCHRONIZING", redoQueueKb: 60_000L, redoRateKbPerSecond: 2_000L));

    [Fact]
    public async Task A_redo_queue_that_was_never_worked_on_is_unknown()
    {
        Assert.Null(await Lag(DBNull.Value, "SYNCHRONIZING", redoQueueKb: 60_000L, redoRateKbPerSecond: 0L));
        Assert.Null(await Lag(DBNull.Value, "SYNCHRONIZING", redoQueueKb: 60_000L));
        Assert.Null(await Lag(DBNull.Value, "SYNCHRONIZING"));
    }

    [Fact]
    public async Task Suspended_data_movement_is_broken_even_with_a_zero_lag()
    {
        Assert.Equal(ReplicaProbe.Broken, await Lag(0L, "SYNCHRONIZING", suspended: true, redoQueueKb: 0L));
        Assert.Equal(ReplicaProbe.Broken, await Lag(DBNull.Value, "NOT SYNCHRONIZING", suspended: true));
    }

    [Fact]
    public async Task The_primary_itself_reports_nothing() =>
        Assert.Null(await Lag(DBNull.Value, "SYNCHRONIZED", primary: true, redoQueueKb: 0L));
}
