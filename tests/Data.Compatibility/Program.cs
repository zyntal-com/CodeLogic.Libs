using System.Data.Common;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Providers;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

var provider = new ExternalProvider();
await using var db = Database.Create("compatibility", provider, new DataConnectionConfig
{
    Provider = provider.Name,
    ConnectionString = "Data Source=:memory:"
}).ValueOrThrow();
if ((await db.SqlScalarAsync<long>($"SELECT {41} + 1")).ValueOrThrow() != 42)
    throw new InvalidOperationException("The external provider returned an unexpected result.");

// Keep this consumer compilable against the stable package. In particular, adding
// an abstract SPI member would prevent this already-compiled type from loading.
/// <summary>Exercises an independently compiled provider against the stable public driver contract.</summary>
sealed class ExternalProvider : DataProvider
{
    /// <summary>SQLite driver used to implement the external provider contract.</summary>
    private static SqliteDataProvider Driver => SqliteDataProvider.Instance;
    /// <inheritdoc />
    public override string Name => Driver.Name;
    /// <inheritdoc />
    public override ProviderCapabilities Capabilities => Driver.Capabilities;
    /// <inheritdoc />
    public override SqlDialect Dialect => Driver.Dialect;
    /// <inheritdoc />
    public override ITypeMapper Types => Driver.Types;
    /// <inheritdoc />
    public override IErrorClassifier Errors => Driver.Errors;
    /// <inheritdoc />
    public override Result<string> BuildConnectionString(DataConnectionConfig config, NodeEndpoint node) =>
        Driver.BuildConnectionString(config, node);
    /// <inheritdoc />
    public override DbDataSource CreateDataSource(DataConnectionConfig config, NodeEndpoint node, string connectionString) =>
        Driver.CreateDataSource(config, node, connectionString);
}
