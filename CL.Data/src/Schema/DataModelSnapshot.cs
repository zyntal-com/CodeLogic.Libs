using CL.Data.Configuration;
using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.Providers;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.Schema;

/// <summary>Design-time model entry point for applications with custom options or fluent mappings.
/// The CLI constructs the selected type using its public parameterless constructor.</summary>
public interface IDataDesignModel
{
    /// <summary>Registers the application's maps and captures the schema for the selected provider.</summary>
    Result<DataModelSnapshot> Capture(DataProvider provider);
}

/// <summary>Provider-specific model schema captured without opening a connection, in dependency order.</summary>
public sealed record DataModelSnapshot(string Provider, IReadOnlyList<TableSchema> Tables)
{
    /// <summary>Captures the same normalized tables used by live schema synchronization.</summary>
    public static Result<DataModelSnapshot> Capture(DataProvider provider, DataConnectionConfig config, IReadOnlyList<EntityMap> maps)
    {
        ArgumentNullException.ThrowIfNull(maps);
        var sorted = maps.OrderBy(m => m.ClrType.FullName, StringComparer.Ordinal).ToArray();
        if (sorted.DistinctBy(m => m.ClrType).Count() != sorted.Length)
            return DataErrors.Validation("The snapshot contains duplicate entity mappings.");
        var tables = new List<TableSchema>(sorted.Length);
        foreach (var map in SchemaSync.Order(sorted, config.NamingPolicy, provider.GetDefaultSchema(config)))
        {
            var table = SchemaBuilder.FromMap(map, provider, config);
            if (table.IsFailure) return table.Error!;
            tables.Add(table.Value!);
        }
        if (tables.DistinctBy(t => (t.Schema, t.Name)).Count() != tables.Count)
            return DataErrors.Validation("Multiple entity mappings target the same snapshot table.");
        return new DataModelSnapshot(provider.Name, tables);
    }

    /// <summary>Builds a reviewable script from a previous snapshot without reading or changing a database.</summary>
    public Result<SchemaScript> ScriptFrom(DataModelSnapshot previous, DataProvider provider)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (Provider != provider.Name || previous.Provider != Provider)
            return DataErrors.Validation("Both model snapshots must belong to the selected provider.");
        if (previous.Tables.Any(old => !Tables.Any(t => t.Name == old.Name && t.Schema == old.Schema)))
            return DataErrors.Unsupported("Removing or renaming a table requires an explicit migration.");
        var tables = new List<SchemaScriptTable>();
        var closing = new List<SchemaScriptTable>();
        var later = Tables.Select(t => (t.Schema, t.Name)).ToHashSet();
        foreach (var table in Tables)
        {
            later.Remove((table.Schema, table.Name));
            var before = previous.Tables.FirstOrDefault(t => t.Name == table.Name && t.Schema == table.Schema);
            if (before is not null && RequiresExplicitMigration(table, before))
                return DataErrors.Unsupported($"Table '{table.Name}' has a key, identity, default or storage change that requires an explicit migration.");
            var plan = SchemaDiff.Compare(table, before, SchemaSyncLevel.Full);
            if (plan.IsEmpty) continue;
            if (plan.Pending.Count != 0)
                return DataErrors.Unsupported($"Table '{table.Name}' has changes that require an explicit migration.");
            if (plan.Apply.Any(c => c is DropColumnChange) && plan.Apply.Any(c => c is AddColumnChange))
                return DataErrors.Unsupported($"Table '{table.Name}' adds and drops columns together. Specify PreviousName for a rename or write an explicit migration.");
            if (plan.Apply.Any(provider.Ddl.RequiresLiveSchema))
                return DataErrors.Unsupported($"Changes on '{table.Name}' require live catalog metadata. Use live schema scripting or an explicit migration.");
            var name = table.Schema is null ? table.Name : $"{table.Schema}.{table.Name}";
            // Keys between tables that reference each other are added once all of them exist.
            var (now, deferred) = SchemaSync.SplitForwardKeys(provider.Ddl, plan.Apply, later);
            try
            {
                if (now.Count > 0) tables.Add(new(name, now, plan.Pending, provider.Ddl.GenerateAll(now, before)));
                if (deferred.Count > 0) closing.Add(new(name, deferred, [], provider.Ddl.GenerateAll(deferred)));
            }
            catch (SqlRenderException ex) { return DataErrors.Unsupported(ex.Message); }
        }
        return new SchemaScript(Provider, SchemaSyncLevel.Full, provider.Ddl.SessionSetup, provider.Ddl.SessionTeardown, [.. tables, .. closing]);
    }

    /// <summary>Detects changes to keys, defaults or physical storage that the offline migration cannot safely generate.</summary>
    private static bool RequiresExplicitMigration(TableSchema table, TableSchema before)
    {
        if (!table.PrimaryKey.SequenceEqual(before.PrimaryKey) || table.Comment != before.Comment ||
            !table.Options.OrderBy(p => p.Key, StringComparer.Ordinal).SequenceEqual(before.Options.OrderBy(p => p.Key, StringComparer.Ordinal)))
            return true;
        foreach (var column in table.Columns)
        {
            var old = before.Column(column.Name) ?? (column.PreviousName is { } name ? before.Column(name) : null);
            if (old is not null && (old.Identity != column.Identity || old.DefaultSql != column.DefaultSql ||
                old.Comment != column.Comment || old.Json != column.Json || old.OnUpdateSql != column.OnUpdateSql ||
                (column.CharacterSet is null && old.Collation != column.Collation))) return true;
        }
        return false;
    }
}
