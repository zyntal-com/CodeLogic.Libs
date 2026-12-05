using CL.Data.PostgreSql;
using CL.Data.Providers;
using Data.Conformance;

namespace Data.PostgreSql.Tests;

/// <summary>Runs the native failover sequence against synchronous PostgreSQL managed by Patroni.</summary>
public sealed class PatroniFailoverTests : NativeFailoverSuite
{
    /// <inheritdoc />
    protected override DataProvider Provider => PostgreSqlDataProvider.Instance;
    /// <inheritdoc />
    protected override string FixtureVariable => "CL_DATA_PATRONI_FIXTURE";
    /// <inheritdoc />
    protected override string ComposeFile => "postgres-cluster.yml";
    /// <inheritdoc />
    protected override string ServicePrefix => "pg";
    /// <inheritdoc />
    protected override string DatabaseName => "postgres";
    /// <inheritdoc />
    protected override string ConnectionString(int member) =>
        $"Host=127.0.0.1;Port={15540 + member};Username=postgres;Database=postgres";
    /// <inheritdoc />
    protected override string IdentitySql => "SELECT inet_server_addr()::text";
    /// <inheritdoc />
    protected override string ClusterIdSql => "SELECT system_identifier::text FROM pg_control_system()";
    /// <inheritdoc />
    protected override string ReadOnlySql => "SELECT pg_is_in_recovery()::integer";
}
