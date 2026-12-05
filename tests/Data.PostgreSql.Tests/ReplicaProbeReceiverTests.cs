using System.Data;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.PostgreSql;
using CL.Data.Routing;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.PostgreSql.Tests;

/// <summary>A standby that lost its primary is not "caught up": canned results, and a live standby pair when available.</summary>
[Collection("postgresql-replicas")]
public sealed class ReplicaProbeReceiverTests
{
    private static async Task<long?> Lag(params (string Name, object Value)[] columns)
    {
        var table = new DataTable();
        foreach (var (name, value) in columns) table.Columns.Add(name, value is DBNull ? typeof(object) : value.GetType());
        table.Rows.Add(columns.Select(c => c.Value).ToArray());
        using var reader = table.CreateDataReader();
        Assert.True(await reader.ReadAsync());
        return await new PostgreSqlReplicaProbe().ReadLagMsAsync(reader, CancellationToken.None);
    }

    [Fact]
    public async Task A_stopped_receiver_is_broken_whatever_the_lag_says() =>
        Assert.Equal(ReplicaProbe.Broken, await Lag(("lag_ms", 0m), ("receiver_stopped", 1)));

    [Fact]
    public async Task A_running_receiver_reports_the_lag() => Assert.Equal(1500L, await Lag(("lag_ms", 1500.4m), ("receiver_stopped", 0)));

    [Fact]
    public async Task Nothing_replayed_yet_is_unknown_not_caught_up() => Assert.Null(await Lag(("lag_ms", DBNull.Value), ("receiver_stopped", 0)));

    [Fact]
    public async Task Clock_skew_does_not_report_a_negative_lag() => Assert.Equal(0L, await Lag(("lag_ms", -40m), ("receiver_stopped", 0)));

    private static Database Create(int port, bool withReplica)
    {
        var config = new DataConnectionConfig
        {
            Provider = "postgresql", Host = "127.0.0.1", Port = port, Database = "cl_data", Username = "postgres", Password = "",
            SslMode = DataSslMode.Disable, RetryCount = 0, CircuitBreakerThreshold = 0,
        };
        if (withReplica) config.Replicas = [new ReplicaConfig { Name = "replica", Host = "127.0.0.1", Port = 15534 }];
        return Database.Create("pg-probe-" + Guid.NewGuid().ToString("N")[..8], PostgreSqlDataProvider.Instance, config).ValueOrThrow();
    }

    private static async Task SetConnInfo(Database standby, string conninfo)
    {
        (await standby.ExecuteSqlAsync(SqlText.Raw($"ALTER SYSTEM SET primary_conninfo = '{conninfo.Replace("'", "''", StringComparison.Ordinal)}'"))).ValueOrThrow();
        Assert.True((await standby.SqlScalarAsync<bool>(SqlText.Raw("SELECT pg_reload_conf()"))).ValueOrThrow());
    }

    private static async Task Eventually(Func<Task<bool>> condition, string what)
    {
        for (var i = 0; i < 300; i++)
        {
            if (await condition()) return;
            await Task.Delay(100);
        }
        Assert.Fail($"Timed out waiting for {what}.");
    }

    /// <summary>Uses the pair of <c>tests/replicas/docker-compose.yml</c>: the standby's receiver is pointed at a dead port and back.</summary>
    [SkippableFact]
    public async Task A_live_standby_that_lost_its_primary_is_broken_until_it_streams_again()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("CL_DATA_REPLICAS") == "1",
            "CL_DATA_REPLICAS is not 1 (start tests/replicas/docker-compose.yml first).");
        await using var db = Create(15533, withReplica: true);
        await using var standby = Create(15534, withReplica: false);
        var replica = db.Replicas[0];

        (await db.ExecuteSqlAsync(SqlText.Raw("CREATE TABLE IF NOT EXISTS probe_receiver (id bigserial PRIMARY KEY, v int NOT NULL)"))).ValueOrThrow();
        await Eventually(async () => await db.ProbeReplicasAsync() == 1 && replica.LagMs == 0, "the standby to be caught up");

        var conninfo = (await standby.SqlScalarAsync<string>(SqlText.Raw("SHOW primary_conninfo"))).ValueOrThrow()!;
        try
        {
            await SetConnInfo(standby, "host=127.0.0.1 port=9 connect_timeout=1");
            await Eventually(async () => await db.ProbeReplicasAsync() == 1 && replica.LagMs == ReplicaProbe.Broken, "the lost primary to be noticed");

            // The primary keeps committing; the standby has replayed everything it received and must still not look caught up.
            (await db.ExecuteSqlAsync(SqlText.Raw("INSERT INTO probe_receiver (v) VALUES (1)"))).ValueOrThrow();
            Assert.Equal(1, await db.ProbeReplicasAsync());
            Assert.Equal(ReplicaProbe.Broken, replica.LagMs);
        }
        finally
        {
            await SetConnInfo(standby, conninfo);   // pg_basebackup -R wrote it to postgresql.auto.conf: put it back, never RESET
        }
        Assert.Equal(conninfo, (await standby.SqlScalarAsync<string>(SqlText.Raw("SHOW primary_conninfo"))).ValueOrThrow());
        await Eventually(async () => await db.ProbeReplicasAsync() == 1 && replica.LagMs is >= 0 and < 5000, "the standby to stream again");
    }
}
