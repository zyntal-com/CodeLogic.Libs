using CL.Data.Configuration;
using CL.Data.PostgreSql;
using CL.Data.Providers;
using CodeLogic.Core.Results;
using Npgsql;

namespace Data.PostgreSql.Tests;

/// <summary>What a replica's connection string takes from the primary and what it keeps of its own.</summary>
public sealed class ReplicaEndpointTests
{
    private static NpgsqlConnectionStringBuilder Build(DataConnectionConfig config, ReplicaConfig replica) =>
        new(PostgreSqlDataProvider.Instance.BuildConnectionString(config, NodeEndpoint.Replica(config, replica)).ValueOrThrow());

    private static DataConnectionConfig Discrete() =>
        new() { Provider = "postgresql", Host = "db1", Port = 5433, Database = "app", Username = "app", Password = "pw" };

    [Fact]
    public void Own_connection_string_is_not_overwritten_by_the_primary()
    {
        var cs = Build(Discrete(), new ReplicaConfig { Name = "r1", ConnectionString = "Host=db2;Username=ro;Password=x" });
        Assert.Equal(("db2", 5432, "ro", "x"), (cs.Host, cs.Port, cs.Username, cs.Password));
    }

    [Fact]
    public void Own_connection_string_wins_over_a_primary_with_both_forms()
    {
        var config = Discrete();
        config.ConnectionString = "Host=db0;Port=5499;Username=postgres;Password=rootpw;Application Name=primary-app";
        var cs = Build(config, new ReplicaConfig { Name = "r1", ConnectionString = "Host=db2;Port=5440;Username=ro;Password=x" });
        Assert.Equal(("db2", 5440, "ro", "x"), (cs.Host, cs.Port, cs.Username, cs.Password));
        Assert.Null(cs.ApplicationName);
    }

    [Fact]
    public void Own_discrete_settings_apply_on_top_of_the_own_connection_string()
    {
        var cs = Build(Discrete(), new ReplicaConfig
        {
            Name = "r1", ConnectionString = "Host=db2;Port=5440;Username=ro;Password=x", Host = "db3", Port = 5441, Username = "ro2", Password = "y",
        });
        Assert.Equal(("db3", 5441, "ro2", "y"), (cs.Host, cs.Port, cs.Username, cs.Password));

        cs = Build(Discrete(), new ReplicaConfig { Name = "r1", ConnectionString = "Host=db2;Username=ro;Password=x", Username = "ro2" });
        Assert.Equal(("db2", "ro2", "x"), (cs.Host, cs.Username, cs.Password));
    }

    [Fact]
    public void Without_a_connection_string_the_primary_settings_are_inherited()
    {
        var cs = Build(Discrete(), new ReplicaConfig { Name = "r1", Host = "db9" });
        Assert.Equal(("db9", 5433, "app", "pw"), (cs.Host, cs.Port, cs.Username, cs.Password));

        cs = Build(Discrete(), new ReplicaConfig { Name = "r1", Host = "db9", Port = 5434, Username = "ro", Password = "x" });
        Assert.Equal(("db9", 5434, "ro", "x"), (cs.Host, cs.Port, cs.Username, cs.Password));

        var config = new DataConnectionConfig { Provider = "postgresql", ConnectionString = "Host=db1;Port=5433;Database=app;Username=u;Password=p;Application Name=primary-app" };
        cs = Build(config, new ReplicaConfig { Name = "r1", Host = "db9", Username = "ro" });
        Assert.Equal(("db9", 5433, "app", "ro", "p"), (cs.Host, cs.Port, cs.Database, cs.Username, cs.Password));
        Assert.Equal("primary-app", cs.ApplicationName);
    }
}
