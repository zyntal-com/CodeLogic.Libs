using CL.Data.PostgreSql;
using CL.Data.Providers;
using Data.Conformance;

namespace Data.PostgreSql.Tests;

public sealed class PatroniFailoverTests : NativeFailoverSuite
{
    protected override DataProvider Provider => PostgreSqlDataProvider.Instance;
    protected override string FixtureVariable => "CL_DATA_PATRONI_FIXTURE";
    protected override string ComposeFile => "postgres-cluster.yml";
    protected override string ServicePrefix => "pg";
    protected override string DatabaseName => "postgres";
    protected override string ConnectionString(int member) =>
        $"Host=127.0.0.1;Port={15540 + member};Username=postgres;Database=postgres";
    protected override string IdentitySql => "SELECT inet_server_addr()::text";
    protected override string ClusterIdSql => "SELECT system_identifier::text FROM pg_control_system()";
    protected override string ReadOnlySql => "SELECT pg_is_in_recovery()::integer";
}
