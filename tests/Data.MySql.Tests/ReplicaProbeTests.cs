using System.Data;
using CL.Data.MySql;
using CL.Data.Routing;

namespace Data.MySql.Tests;

/// <summary>Replica lag parsing against canned server output.</summary>
public sealed class ReplicaProbeTests
{
    private static async Task<long?> Lag(ReplicaProbe probe, (string Name, object Value)[] columns)
    {
        var table = new DataTable();
        foreach (var (name, value) in columns) table.Columns.Add(name, value is DBNull ? typeof(object) : value.GetType());
        table.Rows.Add(columns.Select(c => c.Value).ToArray());
        using var reader = table.CreateDataReader();
        Assert.True(await reader.ReadAsync());
        return await probe.ReadLagMsAsync(reader, CancellationToken.None);
    }

    [Fact]
    public async Task Caught_up() => Assert.Equal(0L, await Lag(new MySqlReplicaProbe(), [("Seconds_Behind_Source", 0L)]));

    [Fact]
    public async Task Behind() => Assert.Equal(7000L, await Lag(new MySqlReplicaProbe(), [("Seconds_Behind_Source", 7L)]));

    [Fact]
    public async Task MariaDb_lag() => Assert.Equal(2000L, await Lag(new MySqlReplicaProbe(), [("Seconds_Behind_Master", 2L), ("Slave_IO_Running", "Yes"), ("Slave_SQL_Running", "Yes")]));

    /// <summary>Checks that a receiver reporting purged required GTIDs exposes missing source history.</summary>
    [Fact]
    public async Task Purged_required_gtids_report_missing_source_history()
    {
        var table = new DataTable();
        table.Columns.Add("Replica_IO_Running");
        table.Columns.Add("Last_IO_Errno", typeof(int));
        table.Columns.Add("Last_IO_Error");
        table.Rows.Add("No", 1236, "The source has purged binary logs containing GTIDs that the replica requires.");
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        var sample = await new MySqlReplicaProbe().ReadSampleAsync(reader, default);
        Assert.True(sample.SourceHistoryMissing);
        Assert.Equal(ReplicaProbe.Broken, sample.LagMs);
    }

    [Fact]
    public async Task Connecting() => Assert.Equal(ReplicaProbe.Broken, await Lag(new MySqlReplicaProbe(), [("Seconds_Behind_Source", 0L), ("Replica_IO_Running", "Connecting"), ("Replica_SQL_Running", "Yes")]));

    [Fact]
    public async Task Multi_channel_lag_uses_the_slowest_channel()
    {
        var table = new DataTable();
        table.Columns.Add("Seconds_Behind_Source", typeof(long));
        table.Columns.Add("Replica_IO_Running", typeof(string));
        table.Columns.Add("Replica_SQL_Running", typeof(string));
        table.Rows.Add(1L, "Yes", "Yes");
        table.Rows.Add(7L, "Yes", "Yes");
        using var reader = table.CreateDataReader();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(7000L, await new MySqlReplicaProbe().ReadLagMsAsync(reader, CancellationToken.None));
    }

    [Fact]
    public async Task Stopped() => Assert.Equal(ReplicaProbe.Broken, await Lag(new MySqlReplicaProbe(), [("Seconds_Behind_Source", DBNull.Value)]));
}
