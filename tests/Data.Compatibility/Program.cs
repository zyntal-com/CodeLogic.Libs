using System.Data.Common;
using CL.Data;
using CL.Data.Caching;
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

// The result cache: the released CL.Data binds to CL.Common's cache store, so this also guards a deployment that pairs
// an older CL.Data with a newer CL.Common (verify.ps1 runs the released build of this program with the current CL.Common).
var file = Path.Combine(Path.GetTempPath(), $"cl-data-compat-{Guid.NewGuid():N}.db");
try
{
    using var cache = new DataCache(new DataCacheConfig { MaxEntries = 100, MaxMemoryMb = 16 });
    await using (var cached = Database.Create("compatibility-cache", SqliteDataProvider.Instance,
        new DataConnectionConfig { Provider = "sqlite", Database = file }, new DatabaseOptions { Cache = cache }).ValueOrThrow())
    {
        (await cached.Schema.SyncAsync<CompatNote>()).ValueOrThrow();
        var note = (await cached.Repository<CompatNote>().InsertAsync(new CompatNote { Text = "first" })).ValueOrThrow();

        async Task<string?> ReadAsync() =>
            (await cached.Query<CompatNote>().Where(n => n.Id == note.Id).WithCache(TimeSpan.FromMinutes(5)).FirstOrDefaultAsync()).ValueOrThrow()?.Text;

        if (await ReadAsync() != "first" || await ReadAsync() != "first" || cache.Hits != 1 || cache.Misses != 1 || cache.Statistics.Count != 1)
            throw new InvalidOperationException($"The result cache did not serve the second read (hits {cache.Hits}, misses {cache.Misses}).");

        note.Text = "second";
        (await cached.Repository<CompatNote>().UpdateAsync(note)).ValueOrThrow();
        if (await ReadAsync() != "second")
            throw new InvalidOperationException("A write did not drop the cached result.");

        cache.Invalidate(["compatibility-cache|*"]);
        cache.Clear();
        if (cache.Statistics.Count != 0)
            throw new InvalidOperationException("Clearing the cache left entries behind.");
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    foreach (var leftover in new[] { file, file + "-wal", file + "-shm" })
        if (File.Exists(leftover)) File.Delete(leftover);
}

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

/// <summary>A row read through the result cache (reflection mapping: this consumer has no source generator).</summary>
[Table(Name = "compat_notes")]
public sealed class CompatNote
{
    /// <summary>Key.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Content.</summary>
    public string Text { get; set; } = "";
}
