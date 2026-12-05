using CL.Data.MySql;
using CL.Data.Providers;
using Data.Conformance;

namespace Data.MySql.Tests;

public sealed class InnoDbFailoverTests : NativeFailoverSuite
{
    protected override DataProvider Provider => MySqlDataProvider.Instance;
    protected override string FixtureVariable => "CL_DATA_INNODB_FIXTURE";
    protected override string ComposeFile => "mysql-cluster.yml";
    protected override string ServicePrefix => "member";
    protected override string DatabaseName => "cl_data";
    protected override string ConnectionString(int member) =>
        $"Server=127.0.0.1;Port={33410 + member};User ID=root;Password=cl_data_local_cluster;Database=cl_data";
    protected override string IdentitySql => "SELECT @@hostname";
    protected override string ClusterIdSql => "SELECT @@group_replication_group_name";
    protected override string ReadOnlySql => "SELECT @@global.super_read_only";
}
