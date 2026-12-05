using System.Diagnostics;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Providers;
using CL.Data.Sql;
using CL.Data.Routing;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>Crash, recover and remove the quorum of a dedicated three-node native cluster.</summary>
public abstract class NativeFailoverSuite
{
    /// <summary>Driver used by every member of this fixture.</summary>
    protected abstract DataProvider Provider { get; }
    /// <summary>Environment variable identifying the disposable Compose project.</summary>
    protected abstract string FixtureVariable { get; }
    /// <summary>Compose file containing the cluster services.</summary>
    protected abstract string ComposeFile { get; }
    /// <summary>Prefix used to identify numbered cluster members.</summary>
    protected abstract string ServicePrefix { get; }
    /// <summary>Database shared by all members of the cluster.</summary>
    protected abstract string DatabaseName { get; }
    /// <summary>Returns the connection string for a numbered member.</summary>
    protected abstract string ConnectionString(int member);
    /// <summary>Query returning the current server's identifier.</summary>
    protected abstract string IdentitySql { get; }
    /// <summary>Query returning the cluster identity used for writer verification.</summary>
    protected abstract string ClusterIdSql { get; }
    /// <summary>Query returning one when a member is read-only.</summary>
    protected abstract string ReadOnlySql { get; }
    /// <summary>Exercises a primary crash, successor discovery, rejoin checkpoint and loss of write quorum.</summary>
    [SkippableFact]
    public async Task Writer_loss_old_primary_catch_up_and_quorum_loss()
    {
        var fixture = Environment.GetEnvironmentVariable(FixtureVariable);
        Skip.If(string.IsNullOrEmpty(fixture), "Start the dedicated three-member cluster fixture.");
        var endpoints = Enumerable.Range(1, 3).Select(ConnectionString).ToArray();
        // Build a short-timeout connection to one fixture member.
        DataConnectionConfig Config(string cs) => new()
        {
            Provider = Provider.Name, Database = DatabaseName, ConnectionString = cs, CircuitBreakerThreshold = 0,
            RetryCount = 0, ConnectTimeoutSeconds = 2, CommandTimeoutSeconds = 4, SslMode = DataSslMode.Prefer
        };
        await using var metadata = Database.Create("cluster-metadata", Provider, Config(endpoints[0])).ValueOrThrow();
        var config = Config(endpoints[0]);
        config.ExpectedClusterId = (await metadata.SqlScalarAsync<string>(SqlText.Raw(ClusterIdSql))).ValueOrThrow();
        config.RequireSynchronousWriter = true;
        config.VerifyReplicaRecovery = true;
        config.WriterConnectionStrings = [.. endpoints.Skip(1)];
        config.Replicas = [.. endpoints.Select((cs, n) => new ReplicaConfig { Name = ServicePrefix + (n + 1), ConnectionString = cs })];
        await using var db = Database.Create("cluster", Provider, config).ValueOrThrow();
        var writer = db.ReadFrom(ReadPreference.Primary);
        var services = new Dictionary<string, string>();
        foreach (var replica in config.Replicas)
        {
            await using var member = Database.Create(replica.Name, Provider, Config(replica.ConnectionString!)).ValueOrThrow();
            services.Add((await member.SqlScalarAsync<string>(SqlText.Raw(IdentitySql))).ValueOrThrow()!, replica.Name);
        }
        var original = services[(await writer.SqlScalarAsync<string>(SqlText.Raw(IdentitySql))).ValueOrThrow()!];
        var key = Guid.NewGuid().ToString("N");
        (await writer.ExecuteSqlAsync($"CREATE TABLE IF NOT EXISTS ha_receipt (id VARCHAR(32) PRIMARY KEY, n INT NOT NULL)")).ValueOrThrow();
        (await writer.ExecuteSqlAsync($"INSERT INTO ha_receipt VALUES ({key},1)")).ValueOrThrow();
        string? successor = null;
        try
        {
            await Docker("stop", original);
            await Eventually(async () =>
            {
                var name = await writer.SqlScalarAsync<string>(SqlText.Raw(IdentitySql));
                if (name.IsFailure || services[name.Value!] == original) return false;
                successor = services[name.Value!];
                return true;
            });
            Assert.Equal(1, (await writer.SqlScalarAsync<int>($"SELECT n FROM ha_receipt WHERE id={key}")).ValueOrThrow());
            (await writer.ExecuteSqlAsync($"UPDATE ha_receipt SET n=2 WHERE id={key}")).ValueOrThrow();
            await Docker("start", original);
            await Eventually(async () =>
            {
                await db.ProbeReplicasAsync();
                return db.Replicas.Single(n => n.Name == original).Recovery?.Applied == true;
            });
            var oldIndex = int.Parse(original[^1..]) - 1;
            await using var old = Database.Create("returned", Provider, Config(endpoints[oldIndex])).ValueOrThrow();
            Assert.Equal(2, (await old.SqlScalarAsync<int>($"SELECT n FROM ha_receipt WHERE id={key}")).ValueOrThrow());
            Assert.Equal(1, (await old.SqlScalarAsync<int>(SqlText.Raw(ReadOnlySql))).ValueOrThrow());

            var followers = config.Replicas.Select(r => r.Name).Where(name => name != successor).ToArray();
            try
            {
                // Suspend the majority without replacing its native group membership. The earlier
                // primary crash exercises restart; this phase isolates loss and return of quorum.
                await Task.WhenAll(followers.Select(member => Docker("pause", member)));
                Assert.True((await writer.ExecuteSqlAsync($"UPDATE ha_receipt SET n=3 WHERE id={key}")).IsFailure);
            }
            finally { await Task.WhenAll(followers.Select(member => Docker("unpause", member))); }
            // A timed-out statement can finish as quorum returns. Read its outcome and require
            // that the earlier acknowledged change survived in either case.
            await Eventually(async () =>
            {
                var persisted = await writer.SqlScalarAsync<int>($"SELECT n FROM ha_receipt WHERE id={key}");
                return persisted.IsSuccess && persisted.Value is 2 or 3;
            });
        }
        finally { await Docker("start", original); }

        // Operate only on the service in the explicitly selected Compose project.
        async Task Docker(string action, string member)
        {
            // Target only the compose project explicitly selected by the fixture runner.
            var info = new ProcessStartInfo("docker") { UseShellExecute = false };
            foreach (var arg in new[] { "compose", "-p", fixture!, "-f", Path.Combine(FindRoot(), "tests", "replicas", ComposeFile), action })
                info.ArgumentList.Add(arg);
            if (action == "stop") { info.ArgumentList.Add("-t"); info.ArgumentList.Add("0"); }
            info.ArgumentList.Add(member);
            using var process = Process.Start(info)!;
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
        }
    }

    /// <summary>Locates the repository containing the cluster fixture files.</summary>
    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "tests", "replicas", "mysql-cluster.yml"))) return dir.FullName;
        throw new DirectoryNotFoundException("Cannot locate the cluster fixtures.");
    }

    /// <summary>Polls a cluster assertion until convergence or a bounded timeout.</summary>
    private static async Task Eventually(Func<Task<bool>> condition)
    {
        var deadline = Stopwatch.StartNew();
        do
        {
            if (await condition()) return;
            await Task.Delay(500);
        } while (deadline.Elapsed < TimeSpan.FromSeconds(90));
        Assert.Fail("Cluster did not converge within 90 seconds.");
    }
}
