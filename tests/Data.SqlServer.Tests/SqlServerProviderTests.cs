using System.Data;
using CL.Data;
using CL.Data.Configuration;
using CL.Data.Mapping;
using CL.Data.Providers;
using CL.Data.Sql;
using CL.Data.Schema;
using CL.Data.SqlServer;
using CodeLogic.Core.Results;
using Microsoft.Data.SqlClient;

namespace Data.SqlServer.Tests;

public sealed class SqlServerProviderTests
{
    private static readonly SqlServerDataProvider Provider = SqlServerDataProvider.Instance;

    [Fact]
    public void Connection_string_carries_settings_and_replica_intent()
    {
        var config = new DataConnectionConfig
        {
            Provider = "sqlserver", Host = "sql1", Port = 1444, Database = "app", Username = "u", Password = "p",
            SqlServer = new SqlServerOptions { MultiSubnetFailover = true, ApplicationName = "cl-data", FailoverPartner = "sql2" },
        };
        var primary = new SqlConnectionStringBuilder(Provider.BuildConnectionString(config, NodeEndpoint.Primary(config)).ValueOrThrow());
        Assert.Equal("sql1,1444", primary.DataSource);
        Assert.Equal(("app", "u"), (primary.InitialCatalog, primary.UserID));
        Assert.True(primary.MultiSubnetFailover);
        Assert.Equal(ApplicationIntent.ReadWrite, primary.ApplicationIntent);
        Assert.Equal("sql2", primary.FailoverPartner);

        var replica = new SqlConnectionStringBuilder(Provider.BuildConnectionString(config,
            NodeEndpoint.Replica(config, new ReplicaConfig { Name = "r", Host = "listener" })).ValueOrThrow());
        Assert.Equal(ApplicationIntent.ReadOnly, replica.ApplicationIntent);
        Assert.Equal("", replica.FailoverPartner);                           // mirroring partners belong to the primary only

        config.SqlServer!.Authentication = SqlServerAuthentication.EntraManagedIdentity;
        var entra = new SqlConnectionStringBuilder(Provider.BuildConnectionString(config, NodeEndpoint.Primary(config)).ValueOrThrow());
        Assert.Equal(SqlAuthenticationMethod.ActiveDirectoryManagedIdentity, entra.Authentication);
    }

    [Fact]
    public void Tls_values_in_the_connection_string_win_over_option_defaults()
    {
        var written = new DataConnectionConfig
        {
            Provider = "sqlserver", ConnectionString = "Server=sql1;Database=app;Encrypt=False;TrustServerCertificate=True",
        };
        var cs = new SqlConnectionStringBuilder(Provider.BuildConnectionString(written, NodeEndpoint.Primary(written)).ValueOrThrow());
        Assert.Equal(SqlConnectionEncryptOption.Optional, cs.Encrypt);
        Assert.True(cs.TrustServerCertificate);

        var defaults = new DataConnectionConfig { Provider = "sqlserver", ConnectionString = "Server=sql1;Database=app" };
        cs = new SqlConnectionStringBuilder(Provider.BuildConnectionString(defaults, NodeEndpoint.Primary(defaults)).ValueOrThrow());
        Assert.Equal(SqlConnectionEncryptOption.Mandatory, cs.Encrypt);   // option default: encrypt
        Assert.False(cs.TrustServerCertificate);

        written.SslMode = DataSslMode.VerifyFull;                         // an explicit sslMode still applies
        cs = new SqlConnectionStringBuilder(Provider.BuildConnectionString(written, NodeEndpoint.Primary(written)).ValueOrThrow());
        Assert.False(cs.TrustServerCertificate);
        Assert.Equal(SqlConnectionEncryptOption.Mandatory, cs.Encrypt);
    }

    [Theory]
    [InlineData(DataSslMode.Require, true)]
    [InlineData(DataSslMode.VerifyCA, false)]
    [InlineData(DataSslMode.VerifyFull, false)]
    public void Required_tls_modes_enforce_encryption(DataSslMode mode, bool trustCertificate)
    {
        var config = new DataConnectionConfig
        {
            Provider = "sqlserver", ConnectionString = "Server=sql1;Encrypt=False;TrustServerCertificate=True", SslMode = mode,
        };
        var cs = new SqlConnectionStringBuilder(Provider.BuildConnectionString(config, NodeEndpoint.Primary(config)).ValueOrThrow());
        Assert.Equal(SqlConnectionEncryptOption.Mandatory, cs.Encrypt);
        Assert.Equal(trustCertificate, cs.TrustServerCertificate);
    }

    [Fact]
    public void Required_tls_preserves_strict_encryption()
    {
        var config = new DataConnectionConfig { ConnectionString = "Server=sql1;Encrypt=Strict", SslMode = DataSslMode.VerifyFull };
        var cs = new SqlConnectionStringBuilder(Provider.BuildConnectionString(config, NodeEndpoint.Primary(config)).ValueOrThrow());
        Assert.Equal(SqlConnectionEncryptOption.Strict, cs.Encrypt);
        Assert.False(cs.TrustServerCertificate);
    }

    [Fact]
    public void Identity_only_insert_uses_default_values()
    {
        var insert = new InsertStatement(new TableRef("identity_only"), [], [[]]) { Returning = ["Id"] };
        var sql = SqlWriter.Render(insert, Provider.Dialect);
        Assert.Equal("INSERT INTO [identity_only] OUTPUT INSERTED.[Id] DEFAULT VALUES", sql.Text);
        Assert.Empty(sql.Parameters);
        Assert.Throws<SqlRenderException>(() => SqlWriter.Render(insert with { Rows = [[], []] }, Provider.Dialect));
    }

    [Fact]
    public void Ordered_delete_of_composite_keys_uses_updatable_cte()
    {
        var delete = new DeleteStatement(new TableRef("logs", "dbo"))
        {
            Limit = new ParameterExpr(SqlParameterValue.Of(2)), OrderBy = [new(new ColumnExpr("Id"))], KeyColumns = ["Id", "Tag"],
        };
        var sql = SqlWriter.Render(delete, Provider.Dialect);
        Assert.Equal(";WITH [cl_delete] AS (SELECT TOP (@p0) * FROM [dbo].[logs] ORDER BY [Id]) DELETE FROM [cl_delete]", sql.Text);
        Assert.Single(sql.Parameters);
        var collision = SqlWriter.Render(delete with { Table = new TableRef("cl_delete") }, Provider.Dialect);
        Assert.Contains("WITH [cl_delete_rows] AS", collision.Text);
    }

    [Theory]
    [InlineData("ROW", "ROW")]
    [InlineData("page", "PAGE")]
    [InlineData(" none ", "NONE")]
    public void Valid_compression_options_are_normalized(string specified, string expected)
    {
        var table = new TableSchema("t", "dbo", [new ColumnSchema("Id", "int", false)], [])
        {
            Options = new Dictionary<string, string> { [SqlServerTableOptions.DataCompression] = specified },
        };
        Assert.Contains($"DATA_COMPRESSION = {expected}", Provider.Ddl.Generate(new CreateTableChange(table))[0]);
    }

    [Fact]
    public void Unknown_compression_options_are_rejected()
    {
        var table = new TableSchema("t", "dbo", [new ColumnSchema("Id", "int", false)], [])
        {
            Options = new Dictionary<string, string> { [SqlServerTableOptions.DataCompression] = "UNKNOWN" },
        };
        Assert.Throws<SqlRenderException>(() => Provider.Ddl.Generate(new CreateTableChange(table)));
    }

    [Table]
    private sealed class Typed
    {
        [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
        [Column(Size = 50)] public string Name { get; set; } = "";
        public string? Notes { get; set; }
        public bool Flag { get; set; }
        public DateTime When { get; set; }
        public DateTimeOffset At { get; set; }
        [ConcurrencyToken] [Column(DataType = DataType.RowVersion)] public byte[] Stamp { get; set; } = [];
    }

    [Fact]
    public void Store_types_and_parameters()
    {
        var map = EntityAccessorRegistry.Get<Typed>().ValueOrThrow().Map;
        var config = new DataConnectionConfig();
        string Type(string p) => Provider.Types.GetStoreType(map.Property(p), config);
        Assert.Equal("nvarchar(50)", Type(nameof(Typed.Name)));
        Assert.Equal("bit", Type(nameof(Typed.Flag)));
        Assert.Equal("datetime2(7)", Type(nameof(Typed.When)));
        Assert.Equal("datetimeoffset(7)", Type(nameof(Typed.At)));
        Assert.Equal("rowversion", Type(nameof(Typed.Stamp)));

        var when = (SqlParameter)Provider.Types.CreateParameter("@p0", DateTime.UtcNow, null);
        Assert.Equal(SqlDbType.DateTime2, when.SqlDbType);
        var text = (SqlParameter)Provider.Types.CreateParameter("@p1", "short", null);
        Assert.Equal(4000, text.Size);                                           // stable plan-cache bucket
    }

    [Fact]
    public void Failover_hosts_are_rejected_in_favour_of_listeners()
    {
        var config = new DataConnectionConfig { Provider = "sqlserver", Host = "a", Database = "d", FailoverHosts = ["b"] };
        List<CodeLogic.Core.Configuration.ConfigFieldError> errors = [];
        Provider.Validate(config, "c", errors);
        Assert.Contains(errors, e => e.Path == "c.failoverHosts");
    }

    [Fact]
    public void A_ca_certificate_file_is_rejected_instead_of_ignored()
    {
        var config = new DataConnectionConfig { Provider = "sqlserver", Host = "a", Database = "d", SslMode = DataSslMode.VerifyFull, SslCaCertificatePath = "ca.pem" };
        List<CodeLogic.Core.Configuration.ConfigFieldError> errors = [];
        Provider.Validate(config, "c", errors);
        Assert.Contains(errors, e => e.Path == "c.sslCaCertificatePath");
    }
}
