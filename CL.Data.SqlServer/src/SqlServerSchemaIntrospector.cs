using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.SqlServer;

/// <summary>Reads SQL Server tables from the <c>sys.*</c> catalog views.</summary>
public sealed partial class SqlServerSchemaIntrospector : SchemaIntrospector
{
    /// <inheritdoc />
    public override async ValueTask<Result> CheckLogicalBackupAsync(Database db, string table, string? schema, CancellationToken ct)
    {
        var target = db.Provider.Dialect.QuoteTable(table, schema);
        var wideIdentity = await db.SqlScalarAsync<int>(
            $"SELECT COUNT(*) FROM sys.identity_columns WHERE object_id = OBJECT_ID({target}, 'U') AND system_type_id IN (106,108) AND precision > 18",
            SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (wideIdentity.IsFailure) return wideIdentity.Error!;
        if (wideIdentity.Value != 0) return CL.Data.Errors.DataErrors.Unsupported($"Use a native backup for {target}, whose decimal identity can exceed Int64.");

        var indexes = await db.SqlReadAsync(
            $"SELECT name, is_unique, filter_definition FROM sys.indexes WHERE object_id = OBJECT_ID({target}, 'U') AND has_filter = 1",
            r => (Name: Text(r, 0), Unique: Number(r, 1) != 0, Filter: Text(r, 2)), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (indexes.IsFailure) return indexes.Error!;
        foreach (var index in indexes.Value!)
            if (!index.Unique || index.Filter is null || NotNullColumns(index.Filter) is null)
                return CL.Data.Errors.DataErrors.Unsupported($"Use a native backup for {target}, which has filtered index '{index.Name}'.");
        return Result.Success();
    }

    /// <inheritdoc />
    public override async ValueTask<Result<TableSchema?>> ReadTableAsync(Database db, string table, string? schema = null, CancellationToken ct = default)
    {
        var owner = SchemaOf(db, schema) ?? "dbo";
        var qualified = Quote(owner) + "." + Quote(table);

        var columns = await db.SqlReadAsync(
            $"SELECT c.name, t.name, c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, OBJECT_DEFINITION(c.default_object_id), c.collation_name, c.is_sparse, " +
            // The ISJSON check a JSON column is created with: reported, so a restore creates the column with it again.
            $"(SELECT COUNT(*) FROM sys.check_constraints cc WHERE cc.parent_object_id = c.object_id AND cc.parent_column_id = c.column_id AND cc.definition LIKE N'(isjson(%'), " +
            $"TRY_CONVERT(bigint, ic.seed_value), TRY_CONVERT(bigint, ic.increment_value) " +
            $"FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id LEFT JOIN sys.identity_columns ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id WHERE c.object_id = OBJECT_ID({qualified}, 'U') ORDER BY c.column_id",
            r => new ColumnSchema(Text(r, 0)!, db.Provider.NormalizeStoreType(TypeOf(r)), Number(r, 5) != 0, Number(r, 6) != 0, Text(r, 7))
                { Collation = Text(r, 8), Sparse = Number(r, 9) != 0, Json = Number(r, 10) != 0,
                  IdentitySeed = r.IsDBNull(11) ? null : r.GetInt64(11), IdentityIncrement = r.IsDBNull(12) ? null : r.GetInt64(12) }, SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (columns.IsFailure) return columns.Error!;
        if (columns.Value!.Count == 0) return (TableSchema?)null;

        var indexes = await db.SqlReadAsync(
            $"SELECT i.name, i.is_unique, i.is_primary_key, CASE WHEN ic.is_included_column = 1 THEN 1000 + ic.index_column_id ELSE ic.key_ordinal END, " +
            $"col.name, ic.is_descending_key, ic.is_included_column, i.filter_definition, i.is_unique_constraint FROM sys.indexes i " +
            $"JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id " +
            $"JOIN sys.columns col ON col.object_id = ic.object_id AND col.column_id = ic.column_id " +
            $"WHERE i.object_id = OBJECT_ID({qualified}, 'U') AND i.type IN (1, 2) AND i.is_hypothetical = 0",
            r => (Primary: Number(r, 2) != 0, Filter: Text(r, 7), Constraint: Number(r, 8) != 0,
                Row: new IndexColumnRow(Text(r, 0)!, Number(r, 1) != 0, (int)Number(r, 3), Text(r, 4)!, Number(r, 5) != 0, Number(r, 6) != 0)), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (indexes.IsFailure) return indexes.Error!;
        var filters = indexes.Value!.Where(i => !i.Primary).GroupBy(i => i.Row.Index, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (g.First().Filter, g.First().Constraint), StringComparer.Ordinal);

        var foreignKeys = await db.SqlReadAsync(
            $"SELECT fk.name, fkc.constraint_column_id, pc.name, rt.name, SCHEMA_NAME(rt.schema_id), rc.name, " +
            $"fk.delete_referential_action_desc, fk.update_referential_action_desc FROM sys.foreign_keys fk " +
            $"JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id " +
            $"JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id " +
            $"JOIN sys.tables rt ON rt.object_id = fkc.referenced_object_id " +
            $"JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id " +
            $"WHERE fk.parent_object_id = OBJECT_ID({qualified}, 'U')",
            r => new ForeignKeyColumnRow(Text(r, 0)!, (int)Number(r, 1), Text(r, 2)!, Text(r, 3)!, Text(r, 4), Text(r, 5)!,
                ParseAction(Text(r, 6)), ParseAction(Text(r, 7))), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (foreignKeys.IsFailure) return foreignKeys.Error!;

        var special = await db.SqlReadAsync(
            $"SELECT name, CASE WHEN has_filter = 1 THEN 'partial' ELSE LOWER(type_desc) END, filter_definition, is_unique FROM sys.indexes " +
            $"WHERE object_id = OBJECT_ID({qualified}, 'U') AND name IS NOT NULL AND is_hypothetical = 0 AND (type NOT IN (0, 1, 2) OR has_filter = 1)",
            r => (Index: new UnmanagedIndex(Text(r, 0)!, Text(r, 1)!), Filter: Text(r, 2), Unique: Number(r, 3) != 0), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (special.IsFailure) return special.Error!;

        return new TableSchema(table, owner, columns.Value!,
            indexes.Value!.Where(i => i.Primary).OrderBy(i => i.Row.Ordinal).Select(i => i.Row.Column).ToArray())
        {
            // A unique index is filtered to rows without NULLs where its key allows them (see the DDL generator): report
            // the filter the index really has, so a backup recreates it and the diff sees an index that lacks it. A filter
            // of another form cannot be modeled and stays uncompared; so does a UNIQUE constraint, which DROP INDEX
            // cannot replace.
            // An index filtered by anything else is left out: table sync could only drop it.
            Indexes = BuildIndexes(indexes.Value!.Where(i => !i.Primary && (i.Filter is null || NotNullColumns(i.Filter) is not null)).Select(i => i.Row))
                .Select(i => i.Unique && !filters[i.Name].Constraint && NotNullColumns(filters[i.Name].Filter) is { } notNull
                    ? i with { NullableColumns = notNull, NullFilterKnown = true }
                    : i with { UniqueConstraint = filters[i.Name].Constraint }).ToArray(),
            // The other filtered indexes, and those that are no row-store index at all.
            UnmanagedIndexes = special.Value!.Where(s => s.Filter is null || NotNullColumns(s.Filter) is null).Select(s => s.Index).ToArray(),
            ForeignKeys = BuildForeignKeys(foreignKeys.Value!),
        };
    }

    /// <summary>
    /// The columns of a filter that is a conjunction of <c>[column] IS NOT NULL</c> (none when the index has no filter);
    /// null for any other filter.
    /// </summary>
    internal static string[]? NotNullColumns(string? filter)
    {
        if (filter is null) return [];
        var match = NotNullFilter().Match(filter);
        return match.Success ? match.Groups["column"].Captures.Select(c => c.Value.Replace("]]", "]", StringComparison.Ordinal)).ToArray() : null;
    }

    // sys.indexes.filter_definition as SQL Server normalizes it: ([a] IS NOT NULL AND [b] IS NOT NULL)
    [GeneratedRegex(@"^\(\[(?<column>(?:[^\]]|\]\])+)\] IS NOT NULL(?: AND \[(?<column>(?:[^\]]|\]\])+)\] IS NOT NULL)*\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotNullFilter();

    /// <inheritdoc />
    public override async ValueTask<Result<IReadOnlyList<string>>> ListTablesAsync(Database db, string? schema = null, CancellationToken ct = default)
    {
        var owner = SchemaOf(db, schema) ?? "dbo";
        var tables = await db.SqlQueryAsync<string>($"SELECT name FROM sys.tables WHERE schema_id = SCHEMA_ID({owner}) ORDER BY name", SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        return tables.IsFailure ? tables.Error! : tables.Value!;
    }

    // The declared type from sys.types plus sys.columns sizes, written the way the type mapper writes it.
    private static string TypeOf(DbDataReader r)
    {
        var name = Text(r, 1)!.ToLowerInvariant();
        var maxLength = Number(r, 2);
        var precision = Number(r, 3);
        var scale = Number(r, 4);
        string Size(long length) => length < 0 ? "max" : length.ToString(CultureInfo.InvariantCulture);
        return name switch
        {
            "nvarchar" or "nchar" => $"{name}({(maxLength < 0 ? "max" : Size(maxLength / 2))})",
            "varchar" or "char" or "varbinary" or "binary" => $"{name}({Size(maxLength)})",
            "decimal" or "numeric" => string.Create(CultureInfo.InvariantCulture, $"{name}({precision},{scale})"),
            "datetime2" or "time" or "datetimeoffset" => string.Create(CultureInfo.InvariantCulture, $"{name}({scale})"),
            "timestamp" => "rowversion",
            _ => name,
        };
    }

    private static string Quote(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";
}
