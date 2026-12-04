using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;
using Data.Conformance;

namespace Data.Sqlite.Tests;

/// <summary>
/// Entities that inherit init-only properties and mapping attributes read and write the same with generated and with
/// reflection mapping (run with <c>CL_DATA_FORCE_REFLECTION=1</c> for the latter; the maps are compared in both runs).
/// </summary>
public sealed class InheritedMappingTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"cl-data-inherited-{Guid.NewGuid():N}.db");

    private Database Open() =>
        Database.Create("inherited-" + Guid.NewGuid().ToString("N")[..8], SqliteDataProvider.Instance,
            new DataConnectionConfig { Provider = "sqlite", Database = _path }).ValueOrThrow();

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }

    private static bool Reflection => Environment.GetEnvironmentVariable("CL_DATA_FORCE_REFLECTION") == "1";

    [Fact]
    public void Generated_map_has_the_inherited_key_index_and_column_settings()
    {
        Assert.Contains(typeof(InheritedUser), MappingParity.GeneratedTypes(typeof(InheritedUser).Assembly));
        Assert.Empty(MappingParity.Differences(typeof(InheritedUser)));

        // The map the suite runs with: generated, or by reflection with CL_DATA_FORCE_REFLECTION=1.
        var map = EntityAccessorRegistry.Get<InheritedUser>().ValueOrThrow().Map;
        if (!Reflection) Assert.True(EntityAccessorRegistry.HasGenerated<InheritedUser>());
        Assert.Equal(["Id"], map.Key.Columns.Select(c => c.PropertyName));
        Assert.Equal(["ix_conf_inherited_name", "ix_conf_inherited_tenant_code"], map.Indexes.Select(i => i.Name).Order(StringComparer.Ordinal));
        Assert.Equal(40, map.Columns.Single(c => c.PropertyName == "Code").Size);
        Assert.DoesNotContain(map.Columns, c => c.PropertyName == "Scratch");
    }

    [Fact]
    public void A_generic_base_with_an_init_only_key_is_mapped_by_reflection()
    {
        Assert.DoesNotContain(typeof(KeyedUser), MappingParity.GeneratedTypes(typeof(KeyedUser).Assembly));
        Assert.Equal(["Id"], EntityAccessorRegistry.Get<KeyedUser>().ValueOrThrow().Map.Key.Columns.Select(c => c.PropertyName));
    }

    [Fact]
    public async Task Inherited_init_only_properties_are_materialized()
    {
        await using var db = Open();
        (await db.ExecuteSqlAsync(SqlText.Raw("CREATE TABLE conf_inherited (Id INTEGER PRIMARY KEY, TenantId INTEGER NOT NULL, Code TEXT NOT NULL, Name TEXT NOT NULL)"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("CREATE TABLE conf_inherited_keyed (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL)"))).ValueOrThrow();

        var users = db.Repository<InheritedUser>();
        (await users.InsertAsync(new InheritedUser { Id = 7, TenantId = 3, Code = "c-7", Name = "seven" })).ValueOrThrow();
        var user = (await users.GetByIdAsync(7L)).ValueOrThrow()!;
        Assert.Equal((7L, 3, "c-7", "seven"), (user.Id, user.TenantId, user.Code, user.Name));
        var queried = (await db.Query<InheritedUser>().Where(u => u.TenantId == 3).ToListAsync()).ValueOrThrow();
        Assert.Equal(7L, Assert.Single(queried).Id);

        var keyed = db.Repository<KeyedUser>();
        (await keyed.InsertAsync(new KeyedUser { Id = 9, Name = "nine" })).ValueOrThrow();
        var read = (await keyed.GetByIdAsync(9L)).ValueOrThrow()!;
        Assert.Equal((9L, "nine"), (read.Id, read.Name));
    }
}
