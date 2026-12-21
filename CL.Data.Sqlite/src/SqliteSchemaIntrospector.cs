using System.Text.RegularExpressions;
using CL.Data.Execution;
using CL.Data.Errors;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.Sqlite;

/// <summary>
/// Reads SQLite tables through the <c>pragma_*</c> table-valued functions. SQLite does not report foreign-key
/// names, so they are read from the table's CREATE statement (or generated when the key is unnamed).
/// </summary>
public sealed partial class SqliteSchemaIntrospector : SchemaIntrospector
{
    /// <inheritdoc />
    public override async ValueTask<Result> CheckLogicalBackupAsync(Database db, string table, string? schema, CancellationToken ct)
    {
        var indexes = await db.SqlQueryAsync<string>($"""
            SELECT il.name FROM pragma_index_list({table}, 'main') il
            JOIN pragma_index_xinfo(il.name, 'main') ii
            LEFT JOIN pragma_table_xinfo({table}, 'main') c ON c.cid = ii.cid
            WHERE ii."key" = 1 AND (il.partial OR ii.cid < 0 OR c.hidden <> 0 OR ii.coll <> 'BINARY' COLLATE NOCASE)
            LIMIT 1
            """, SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (indexes.IsFailure) return indexes.Error!;
        return indexes.Value!.Count == 0 ? Result.Success() : DataErrors.Unsupported($"Use a SQLite snapshot for '{table}': logical backup cannot preserve index '{indexes.Value[0]}'.");
    }

    /// <inheritdoc />
    public override async ValueTask<Result<TableSchema?>> ReadTableAsync(Database db, string table, string? schema = null, CancellationToken ct = default)
    {
        // SQLite identifiers are case-insensitive (ASCII); use the catalog's canonical spelling and combine
        // the CREATE statement with column metadata. Only the first row carries the potentially large DDL text.
        var columns = await db.SqlReadAsync($"""
            SELECT CASE WHEN c.cid = 0 OR c.cid IS NULL THEN s.name END,
                   CASE WHEN c.cid = 0 OR c.cid IS NULL THEN s.sql END,
                   c.name, c.type, c."notnull", c.dflt_value, c.pk, c.hidden
            FROM main.sqlite_master s LEFT JOIN pragma_table_xinfo(s.name, 'main') c
            WHERE s.type = 'table' AND s.name = {table} COLLATE NOCASE ORDER BY c.cid
            """, r => (Table: Text(r, 0), Create: Text(r, 1), Name: Text(r, 2), Type: Text(r, 3) ?? "",
                NotNull: Number(r, 4) != 0, Default: Text(r, 5), Pk: (int)Number(r, 6), Hidden: Number(r, 7)), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (columns.IsFailure) return columns.Error!;
        if (columns.Value!.Count == 0 || columns.Value[0].Create is not { } sql) return (TableSchema?)null;
        table = columns.Value[0].Table!;

        var indexes = await db.SqlReadAsync($"""
            SELECT il.name, il."unique", ii.seqno, ii.name, ii."desc", ii.cid, il.partial, ii.coll, s.sql
            FROM pragma_index_list({table}, 'main') il
            JOIN pragma_index_xinfo(il.name, 'main') ii
            LEFT JOIN main.sqlite_master s ON s.type = 'index' AND s.name = il.name
            WHERE il.origin <> 'pk' AND ii."key" = 1
            """, r => (Row: new IndexColumnRow(Text(r, 0)!, Number(r, 1) != 0, (int)Number(r, 2), Text(r, 3) ?? "", Number(r, 4) != 0, false),
                Partial: Number(r, 6) != 0, Expression: Number(r, 5) < 0,
                Advanced: Number(r, 5) < 0 || Number(r, 6) != 0 ||
                    (!string.Equals(Text(r, 7), "BINARY", StringComparison.OrdinalIgnoreCase) && Text(r, 8) is { } indexSql && IndexCollation().IsMatch(indexSql)),
                Sql: Text(r, 8)),
                SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (indexes.IsFailure) return indexes.Error!;
        // A key column also reports the collation it inherits from its column: only a COLLATE written in the index itself counts.
        // Partial, expression and explicitly collated indexes have no portable shape. Keep their exact definitions
        // outside the model so schema sync neither mistakes them for ordinary indexes nor silently drops them.
        var generated = columns.Value.Where(c => c.Hidden is 2 or 3).Select(c => c.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var indexGroups = indexes.Value!.GroupBy(i => i.Row.Index, StringComparer.OrdinalIgnoreCase).ToArray();
        var advanced = indexGroups.Where(g => g.Any(i => i.Advanced && i.Sql is not null || generated.Contains(i.Row.Column))).ToArray();
        var advancedNames = advanced.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var triggers = await db.SqlQueryAsync<string>($"SELECT sql FROM main.sqlite_master WHERE type = 'trigger' AND tbl_name = {table} COLLATE NOCASE AND sql IS NOT NULL ORDER BY name", SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (triggers.IsFailure) return triggers.Error!;

        var foreignKeys = await db.SqlReadAsync(
            $"""
            SELECT f.id, f.seq, f."table", f."from",
                   coalesce(f."to", (SELECT p.name FROM pragma_table_info(f."table", 'main') p WHERE p.pk = f.seq + 1)),
                   f.on_update, f.on_delete
            FROM pragma_foreign_key_list({table}, 'main') f
            """,
            r =>
            {
                var from = Text(r, 3)!;
                return (Id: Number(r, 0), Row: new ForeignKeyColumnRow("", (int)Number(r, 1), from, Text(r, 2)!, null, Text(r, 4) ?? from,
                    ParseAction(Text(r, 6)), ParseAction(Text(r, 5))));
            }, SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (foreignKeys.IsFailure) return foreignKeys.Error!;
        var fkGroups = foreignKeys.Value!.GroupBy(f => f.Id).OrderBy(g => g.Key).ToArray();
        var names = fkGroups.Length == 0 ? [] : SqliteNativeSchema.ForeignKeyNames(sql);
        var usedNames = names.OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<ForeignKeySchema> keys = [];
        foreach (var group in fkGroups)
        {
            var rows = group.OrderBy(f => f.Row.Ordinal).Select(f => f.Row).ToArray();
            var name = names.Length == fkGroups.Length ? names[(int)group.Key] : null;
            if (name is null)
            {
                name = $"fk_{table}_{rows[0].Column}";
                while (!usedNames.Add(name)) name += "_" + group.Key;
            }
            keys.AddRange(BuildForeignKeys(rows.Select(row => row with { Name = name })));
        }

        var pk = columns.Value.Where(c => c.Pk > 0).OrderBy(c => c.Pk).Select(c => c.Name!).ToArray();
        var autoincrement = AutoIncrement().IsMatch(sql);
        var provider = db.Provider;
        var result = new TableSchema(table, null,
            columns.Value.Where(c => c.Name is not null && c.Hidden == 0).Select(c => new ColumnSchema(c.Name!, provider.NormalizeStoreType(c.Type),
                !c.NotNull && c.Pk == 0,
                autoincrement && pk.Length == 1 && c.Pk == 1 && c.Type.Equals("integer", StringComparison.OrdinalIgnoreCase),
                c.Default)).ToArray(),
            pk)
        {
            Indexes = BuildIndexes(indexes.Value!.Where(i => !advancedNames.Contains(i.Row.Index)).Select(i => i.Row)),
            UnmanagedIndexes = advanced.Select(g => new UnmanagedIndex(g.Key,
                g.Any(i => i.Partial) ? "partial" : g.Any(i => i.Expression || generated.Contains(i.Row.Column)) ? "expression" : "collated")).ToArray(),
            ForeignKeys = keys,
            Options = Options(sql),
        };
        try
        {
            result = result with { NativeMetadata = SqliteNativeSchema.Read(table, sql, generated,
                advanced.Where(g => g.First().Sql is not null).ToDictionary(g => g.Key, g => g.First().Sql!, StringComparer.OrdinalIgnoreCase), triggers.Value!) };
        }
        catch (SqlRenderException ex) { return DataErrors.Unsupported(ex.Message); }
        return result;
    }

    /// <inheritdoc />
    public override async ValueTask<Result<IReadOnlyList<string>>> ListTablesAsync(Database db, string? schema = null, CancellationToken ct = default)
    {
        var tables = await db.SqlQueryAsync<string>(
            $"SELECT name FROM main.sqlite_master WHERE type = 'table' AND substr(name, 1, 7) <> 'sqlite_' ORDER BY name", SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        return tables.IsFailure ? tables.Error! : tables.Value!;
    }

    private static Dictionary<string, string> Options(string sql)
    {
        var tail = sql[(sql.LastIndexOf(')') + 1)..];
        Dictionary<string, string> options = [];
        if (tail.Contains("WITHOUT ROWID", StringComparison.OrdinalIgnoreCase)) options["without_rowid"] = "true";
        if (tail.Contains("STRICT", StringComparison.OrdinalIgnoreCase)) options["strict"] = "true";
        return options;
    }

    [GeneratedRegex(@"\bCOLLATE\b", RegexOptions.IgnoreCase)]
    private static partial Regex IndexCollation();

    [GeneratedRegex(@"\bAUTOINCREMENT\b", RegexOptions.IgnoreCase)]
    private static partial Regex AutoIncrement();
}
