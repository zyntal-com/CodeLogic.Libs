using System.Diagnostics;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Routing;
using CL.Data.Sql;
using CL.Data.SqlServer;
using CodeLogic.Core.Results;

namespace Data.SqlServer.Tests;

/// <summary>Exercises recovery routing against a two-member SQL Server read-scale Availability Group.</summary>
public sealed class AvailabilityGroupTests
{
    /// <summary>Verifies exclusion during suspension, catch-up after independent writes and strict writer rejection.</summary>
    [SkippableFact]
    public async Task Suspended_secondary_replays_external_writes_and_read_scale_group_rejects_strict_writer()
    {
        Skip.If(Environment.GetEnvironmentVariable("CL_DATA_AG_FIXTURE") != "1", "Start the dedicated SQL Server AG fixture.");
        // Build a connection string for one of the loopback SQL Server endpoints.
        static string Connection(int port) => $"Server=127.0.0.1,{port};Database=cl_data;User ID=sa;Password=CL_data_ag_local123!;Encrypt=False";
        // Configure an independent database handle for the specified member.
        static DataConnectionConfig Config(int port) => new()
        {
            Provider = "sqlserver", Database = "cl_data", ConnectionString = Connection(port),
            CircuitBreakerThreshold = 0, RetryCount = 0
        };
        var config = Config(15441);
        config.VerifyReplicaRecovery = true;
        config.Replicas = [new ReplicaConfig { Name = "ag2", ConnectionString = Connection(15442) }];
        await using var db = Database.Create("ag", SqlServerDataProvider.Instance, config).ValueOrThrow();
        await using var external = Database.Create("independent-writer", SqlServerDataProvider.Instance, Config(15441)).ValueOrThrow();
        var adminConfig = Config(15442);
        adminConfig.Database = "master";
        await using var secondary = Database.Create("secondary-admin", SqlServerDataProvider.Instance, adminConfig).ValueOrThrow();
        // Probe the secondary and inspect its native redo checkpoint.
        async Task<bool> CaughtUp()
        {
            await db.ProbeReplicasAsync();
            return db.Replicas.Single().Recovery?.Applied == true;
        }
        // Allow the availability group to converge within the fixture deadline.
        static async Task Wait(Func<Task<bool>> condition)
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(90))
            {
                if (await condition()) return;
                await Task.Delay(500);
            }
            Assert.Fail("The availability group did not converge.");
        }
        await Wait(CaughtUp);
        var key = Guid.NewGuid();
        (await external.ExecuteSqlAsync($"IF OBJECT_ID('dbo.ag_receipt') IS NULL CREATE TABLE dbo.ag_receipt(id uniqueidentifier PRIMARY KEY)")).ValueOrThrow();
        (await secondary.ExecuteSqlAsync($"ALTER DATABASE cl_data SET HADR SUSPEND")).ValueOrThrow();
        try
        {
            (await external.ExecuteSqlAsync($"INSERT INTO dbo.ag_receipt VALUES ({key})")).ValueOrThrow();
            await Wait(async () => !await CaughtUp());
            Assert.True((await db.ReadFrom(ReadPreference.ReplicaOnly).SqlScalarAsync<int>($"SELECT 1")).IsFailure);
        }
        finally { (await secondary.ExecuteSqlAsync($"ALTER DATABASE cl_data SET HADR RESUME")).ValueOrThrow(); }
        await Wait(CaughtUp);
        Assert.Equal(1, (await db.ReadFrom(ReadPreference.ReplicaOnly).SqlScalarAsync<int>(
            $"SELECT COUNT(*) FROM dbo.ag_receipt WHERE id={key}")).ValueOrThrow());
        var strict = Config(15441);
        strict.RequireSynchronousWriter = true;
        strict.ExpectedClusterId = (await external.SqlScalarAsync<string>(
            $"SELECT CONVERT(varchar(36),group_database_id) FROM sys.dm_hadr_database_replica_states WHERE database_id=DB_ID() AND is_local=1")).ValueOrThrow();
        var probe = (ISynchronousWriterProbe)SqlServerDataProvider.Instance.ReplicaProbe!;
        Assert.Null((await external.SqlScalarAsync<string>(SqlText.Raw(probe.SynchronousWriterSql))).ValueOrThrow());
        await using var guarded = Database.Create("guarded", SqlServerDataProvider.Instance, strict).ValueOrThrow();
        Assert.True((await guarded.SqlScalarAsync<int>($"SELECT 1")).IsFailure);
    }
}
