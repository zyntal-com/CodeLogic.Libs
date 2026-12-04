using CL.Data.Configuration;
using CL.Data.MySql;
using CL.Data.Providers;
using CodeLogic.Core.Results;
using MySqlConnector;

namespace Data.MySql.Tests;

/// <summary>What a replica's connection string takes from the primary and what it keeps of its own.</summary>
public sealed class ReplicaEndpointTests
{
    private static MySqlConnectionStringBuilder Build(DataConnectionConfig config, ReplicaConfig replica) =>
        new(MySqlDataProvider.Instance.BuildConnectionString(config, NodeEndpoint.Replica(config, replica)).ValueOrThrow());

    private static DataConnectionConfig Discrete() =>
        new() { Provider = "mysql", Host = "db1", Port = 3307, Database = "app", Username = "app", Password = "pw" };

    [Fact]
    public void Own_connection_string_is_not_overwritten_by_the_primary()
    {
        var cs = Build(Discrete(), new ReplicaConfig { Name = "r1", ConnectionString = "Server=db2;User ID=ro;Password=x" });
        Assert.Equal(("db2", 3306u, "ro", "x"), (cs.Server, cs.Port, cs.UserID, cs.Password));
    }

    [Fact]
    public void Own_connection_string_wins_over_a_primary_with_both_forms()
    {
        var config = Discrete();
        config.ConnectionString = "Server=db0;Port=3399;User ID=root;Password=rootpw;AllowUserVariables=true";
        var cs = Build(config, new ReplicaConfig { Name = "r1", ConnectionString = "Server=db2;Port=3310;User ID=ro;Password=x" });
        Assert.Equal(("db2", 3310u, "ro", "x"), (cs.Server, cs.Port, cs.UserID, cs.Password));
        Assert.False(cs.AllowUserVariables);
    }

    [Fact]
    public void Own_discrete_settings_apply_on_top_of_the_own_connection_string()
    {
        var cs = Build(Discrete(), new ReplicaConfig
        {
            Name = "r1", ConnectionString = "Server=db2;Port=3310;User ID=ro;Password=x", Host = "db3", Port = 3311, Username = "ro2", Password = "y",
        });
        Assert.Equal(("db3", 3311u, "ro2", "y"), (cs.Server, cs.Port, cs.UserID, cs.Password));

        cs = Build(Discrete(), new ReplicaConfig { Name = "r1", ConnectionString = "Server=db2;User ID=ro;Password=x", Username = "ro2" });
        Assert.Equal(("db2", "ro2", "x"), (cs.Server, cs.UserID, cs.Password));
    }

    [Fact]
    public void Without_a_connection_string_the_primary_settings_are_inherited()
    {
        var cs = Build(Discrete(), new ReplicaConfig { Name = "r1", Host = "db9" });
        Assert.Equal(("db9", 3307u, "app", "pw"), (cs.Server, cs.Port, cs.UserID, cs.Password));

        cs = Build(Discrete(), new ReplicaConfig { Name = "r1", Host = "db9", Port = 3308, Username = "ro", Password = "x" });
        Assert.Equal(("db9", 3308u, "ro", "x"), (cs.Server, cs.Port, cs.UserID, cs.Password));

        var config = new DataConnectionConfig { Provider = "mysql", ConnectionString = "Server=db1;Port=3307;Database=app;User ID=u;Password=p;AllowUserVariables=true" };
        cs = Build(config, new ReplicaConfig { Name = "r1", Host = "db9", Username = "ro" });
        Assert.Equal(("db9", 3307u, "app", "ro", "p"), (cs.Server, cs.Port, cs.Database, cs.UserID, cs.Password));
        Assert.True(cs.AllowUserVariables);
    }
}
