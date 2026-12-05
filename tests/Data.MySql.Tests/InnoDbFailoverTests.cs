using CL.Data.MySql;
using CL.Data.Providers;
using Data.Conformance;

namespace Data.MySql.Tests;

/// <summary>Runs the native failover sequence against a three-member MySQL InnoDB Cluster.</summary>
public sealed class InnoDbFailoverTests : NativeFailoverSuite
{
    /// <inheritdoc />
    protected override DataProvider Provider => MySqlDataProvider.Instance;
    /// <inheritdoc />
    protected override string FixtureVariable => "CL_DATA_INNODB_FIXTURE";
    /// <inheritdoc />
    protected override string ComposeFile => "mysql-cluster.yml";
    /// <inheritdoc />
    protected override string ServicePrefix => "member";
    /// <inheritdoc />
    protected override string DatabaseName => "cl_data";
    /// <inheritdoc />
    protected override string ConnectionString(int member) =>
        $"Server=127.0.0.1;Port={33410 + member};User ID=root;Password=cl_data_local_cluster;Database=cl_data";
    /// <inheritdoc />
    protected override string IdentitySql => "SELECT @@hostname";
    /// <inheritdoc />
    protected override string ClusterIdSql => "SELECT @@group_replication_group_name";
    /// <inheritdoc />
    protected override string ReadOnlySql => "SELECT @@global.super_read_only";
}
