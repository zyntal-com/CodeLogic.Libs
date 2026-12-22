using System.Text;
using CL.Common.Hashing;
using CL.Data.Configuration;
using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.Providers;
using CodeLogic.Core.Results;

namespace CL.Data.Schema;

/// <summary>Builds the desired <see cref="TableSchema"/> of an entity for a provider and connection.</summary>
public static class SchemaBuilder
{
    /// <summary>The table <paramref name="map"/> should have on <paramref name="provider"/>.</summary>
    public static Result<TableSchema> FromMap(EntityMap map, DataProvider provider, DataConnectionConfig config)
    {
        map = map.HierarchyRoot ?? map;   // a derived type's table is its base type's, with every type's columns
        if (!map.IsTable) return DataErrors.Unsupported($"'{map.ClrType.Name}' is a [DataRow] type and has no table.");
        var names = map.GetNames(config.NamingPolicy);
        var schema = provider.Capabilities.Schemas ? map.Schema ?? provider.GetDefaultSchema(config) : null;
        var maxLength = provider.Capabilities.MaxIdentifierLength;

        var columns = map.Columns.Select(c => new ColumnSchema(
            names.Of(c),
            provider.NormalizeStoreType(provider.Types.GetStoreType(c, config)),
            c.IsNullable,
            c.Has(ColumnRoles.Identity),
            c.DefaultSql)
        {
            PreviousName = c.PreviousName,
            Comment = c.Comment,
            Json = c.DataType == DataType.Json,
            IsGuid = c.DataType == DataType.Guid,
            EmptyValue = (c.Converter as CL.Data.Mapping.Conversion.BuiltInConverter)?.EmptyValue,
            TimeType = c.DataType is DataType.Date or DataType.Time or DataType.DateTime or DataType.DateTimeOffset or DataType.Interval ? c.DataType : null,
            Collation = provider.GetColumnCollation(c),
            CharacterSet = provider.GetColumnCharacterSet(c),
            Sparse = provider.GetColumnSparse(c),
        }).ToArray();

        var includeColumns = provider.Capabilities.IncludeColumns;
        var indexes = map.Indexes.Select(i =>
            {
                var key = i.Columns.Select(c => names.Of(c.Column)).ToList();
                var descending = i.Columns.Select(c => c.Direction == SortOrder.Descending).ToList();
                var include = i.Include.Select(names.Of).ToArray();
                if (!includeColumns)
                {
                    // A covering column must never change a UNIQUE constraint's definition. Providers without
                    // INCLUDE can cover a non-unique index by extending its key, but not a unique one.
                    foreach (var column in include.Where(c => !i.Unique && !key.Contains(c, StringComparer.OrdinalIgnoreCase)))
                    {
                        key.Add(column);
                        descending.Add(false);
                    }
                    include = [];
                }
                return new IndexSchema(
                    i.Name ?? Identifier($"{(i.Unique ? "ux" : "ix")}_{names.Table}_{string.Join("_", i.Columns.Select(c => names.Of(c.Column)))}", maxLength),
                    i.Unique,
                    key.ToArray())
                {
                    Descending = descending.Any(d => d) ? descending.ToArray() : [],
                    Include = include,
                    NullableColumns = i.Columns.Where(c => c.Column.IsNullable).Select(c => names.Of(c.Column)).ToArray(),
                    Filter = string.IsNullOrWhiteSpace(i.Filter) ? null : i.Filter,
                    FullText = i.FullText,
                };
            })
            .ToArray();

        List<ForeignKeySchema> foreignKeys = [];
        foreach (var fk in map.ForeignKeys)
        {
            string table;
            string column;
            string? refSchema = null;
            if (fk.ReferencedEntity is { } entity)
            {
                var referenced = EntityAccessorRegistry.FindMap(entity);
                if (referenced is null)
                    return DataErrors.Validation(
                        $"Foreign key {map.ClrType.Name}.{fk.Column.PropertyName} references {entity.Name}, which is not mapped yet; sync {entity.Name} first.");
                var refNames = referenced.GetNames(config.NamingPolicy);
                table = refNames.Table;
                column = referenced.FindProperty(fk.ReferencedColumn) is { } refColumn ? refNames.Of(refColumn) : fk.ReferencedColumn;
                refSchema = provider.Capabilities.Schemas ? referenced.Schema ?? provider.GetDefaultSchema(config) : null;
            }
            else
            {
                table = fk.ReferencedTable!;
                column = fk.ReferencedColumn;
                refSchema = provider.Capabilities.Schemas ? provider.GetDefaultSchema(config) : null;
            }
            var name = fk.ConstraintName ?? Identifier($"fk_{names.Table}_{names.Of(fk.Column)}", maxLength);
            foreignKeys.Add(new ForeignKeySchema(name, [names.Of(fk.Column)], table, [column])
            {
                ReferencedSchema = refSchema,
                OnDelete = fk.OnDelete,
                OnUpdate = fk.OnUpdate,
            });
        }

        foreach (var fk in map.TableForeignKeys)
        {
            if (string.IsNullOrEmpty(fk.Name) || string.IsNullOrEmpty(fk.ReferencedTable) || fk.Properties.Count == 0 ||
                fk.Properties.Count != fk.ReferencedColumns.Count || fk.ReferencedColumns.Any(string.IsNullOrEmpty))
                return DataErrors.Validation($"Invalid table foreign key '{fk.Name}' on '{map.ClrType.Name}'.");
            var source = new List<string>(fk.Properties.Count);
            foreach (var property in fk.Properties)
            {
                if (map.FindProperty(property) is not { } col)
                    return DataErrors.Validation($"Foreign key '{fk.Name}' references unmapped property '{property}'.");
                source.Add(names.Of(col));
            }
            foreignKeys.Add(new(fk.Name, source, fk.ReferencedTable, fk.ReferencedColumns)
            {
                ReferencedSchema = provider.Capabilities.Schemas ? fk.ReferencedSchema ?? provider.GetDefaultSchema(config) : null,
                OnDelete = fk.OnDelete, OnUpdate = fk.OnUpdate
            });
        }

        IReadOnlyDictionary<string, string> options;
        try { options = provider.TableOptions(map, config); }
        catch (CL.Data.Sql.SqlRenderException ex) { return DataErrors.Validation(ex.Message); }
        return new TableSchema(names.Table, schema, columns, map.Key.Columns.Select(names.Of).ToArray())
        {
            Indexes = indexes,
            ForeignKeys = foreignKeys,
            Options = options,
            Comment = map.Comment,
        };
    }

    /// <summary>
    /// <paramref name="name"/> cut to <paramref name="maxLength"/>; a cut name ends in a short hash of the full name so
    /// different long names stay different.
    /// </summary>
    public static string Identifier(string name, int maxLength)
    {
        if (name.Length <= maxLength) return name;
        var hash = FastHash.ToHex(FastHash.XxHash128(name.AsSpan()))[..8];
        return name[..(maxLength - 9)] + "_" + hash;
    }

    /// <summary>
    /// A stable fingerprint of <paramref name="table"/> (columns, keys, indexes, foreign keys, options). Table sync stores
    /// it and skips tables whose model has not changed since the last sync.
    /// </summary>
    public static string Fingerprint(TableSchema table)
    {
        var sb = new StringBuilder();
        sb.Append("v2|").Append(table.Schema).Append('.').Append(table.Name).Append('|');
        foreach (var c in table.Columns)
        {
            sb.Append(c.Name).Append(':').Append(c.StoreType).Append(c.Nullable ? "?" : "!").Append(c.Identity ? "+" : "").Append('=').Append(c.DefaultSql);
            if (c.CharacterSet is not null) sb.Append("/charset:").Append(c.CharacterSet).Append('/').Append(c.Collation);
            else if (c.Collation is not null) sb.Append("/collation:").Append(c.Collation);
            if (c.Sparse is { } sparse) sb.Append("/sparse:").Append(sparse);
            sb.Append(';');
        }
        sb.Append("|pk:").AppendJoin(',', table.PrimaryKey);
        foreach (var i in table.Indexes.OrderBy(i => i.Name, StringComparer.Ordinal))
            sb.Append("|ix:").Append(i.Name).Append(i.Unique ? "!" : "").AppendJoin(',', i.Columns).Append('/').AppendJoin(',', i.Descending).Append('/').AppendJoin(',', i.Include);
        foreach (var f in table.ForeignKeys.OrderBy(f => f.Name, StringComparer.Ordinal))
            sb.Append("|fk:").Append(f.Name).AppendJoin(',', f.Columns).Append('>').Append(f.ReferencedSchema).Append('.').Append(f.ReferencedTable).AppendJoin(',', f.ReferencedColumns).Append(f.OnDelete).Append(f.OnUpdate);
        foreach (var (key, value) in table.Options.OrderBy(o => o.Key, StringComparer.Ordinal))
            sb.Append("|opt:").Append(key).Append('=').Append(value);
        return FastHash.ToHex(FastHash.XxHash128(sb.ToString().AsSpan()));
    }
}
