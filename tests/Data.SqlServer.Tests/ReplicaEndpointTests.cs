using CL.Data.Configuration;
using CL.Data.Providers;
using CL.Data.SqlServer;
using CodeLogic.Core.Results;
using Microsoft.Data.SqlClient;

namespace Data.SqlServer.Tests;

/// <summary>What a replica's connection string takes from the primary and what it keeps of its own.</summary>
public sealed class ReplicaEndpointTests
{
    private static SqlConnectionStringBuilder Build(DataConnectionConfig config, ReplicaConfig replica) =>
        new(SqlServerDataProvider.Instance.BuildConnectionString(config, NodeEndpoint.Replica(config, replica)).ValueOrThrow());

    private static DataConnectionConfig Discrete() =>
        new() { Provider = "sqlserver", Host = "db1", Port = 1444, Database = "app", Username = "app", Password = "pw" };

    [Fact]
    public void Own_connection_string_is_not_overwritten_by_the_primary()
    {
        var cs = Build(Discrete(), new ReplicaConfig { Name = "r1", ConnectionString = "Server=db2;User ID=ro;Password=x" });
        Assert.Equal(("db2", "ro", "x"), (cs.DataSource, cs.UserID, cs.Password));
        Assert.Equal(ApplicationIntent.ReadOnly, cs.ApplicationIntent);
    }

    [Fact]
    public void Own_connection_string_wins_over_a_primary_with_both_forms()
    {
        var config = Discrete();
        config.ConnectionString = "Server=db0,1499;User ID=sa;Password=rootpw;Application Name=primary-app";
        var cs = Build(config, new ReplicaConfig { Name = "r1", ConnectionString = "Server=db2,1450;User ID=ro;Password=x" });
        Assert.Equal(("db2,1450", "ro", "x"), (cs.DataSource, cs.UserID, cs.Password));
        Assert.NotEqual("primary-app", cs.ApplicationName);
    }

    [Fact]
    public void Own_discrete_settings_apply_on_top_of_the_own_connection_string()
    {
        var cs = Build(Discrete(), new ReplicaConfig
        {
            Name = "r1", ConnectionString = "Server=db2,1450;User ID=ro;Password=x", Host = "db3", Port = 1451, Username = "ro2", Password = "y",
        });
        Assert.Equal(("db3,1451", "ro2", "y"), (cs.DataSource, cs.UserID, cs.Password));

        cs = Build(Discrete(), new ReplicaConfig { Name = "r1", ConnectionString = "Server=db2;User ID=ro;Password=x", Username = "ro2" });
        Assert.Equal(("db2", "ro2", "x"), (cs.DataSource, cs.UserID, cs.Password));
    }

    [Fact]
    public void Without_a_connection_string_the_primary_settings_are_inherited()
    {
        var cs = Build(Discrete(), new ReplicaConfig { Name = "r1", Host = "db9" });
        Assert.Equal(("db9,1444", "app", "pw"), (cs.DataSource, cs.UserID, cs.Password));

        cs = Build(Discrete(), new ReplicaConfig { Name = "r1", Host = "db9", Port = 1445, Username = "ro", Password = "x" });
        Assert.Equal(("db9,1445", "ro", "x"), (cs.DataSource, cs.UserID, cs.Password));

        var config = new DataConnectionConfig { Provider = "sqlserver", ConnectionString = "Server=db1,1444;Database=app;User ID=u;Password=p;Application Name=primary-app" };
        cs = Build(config, new ReplicaConfig { Name = "r1", Host = "db9", Username = "ro" });
        Assert.Equal(("db9", "app", "ro", "p"), (cs.DataSource, cs.InitialCatalog, cs.UserID, cs.Password));
        Assert.Equal("primary-app", cs.ApplicationName);
    }
}
