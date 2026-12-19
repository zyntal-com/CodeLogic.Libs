using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.PostgreSql;

/// <summary>Reads PostgreSQL tables from <c>pg_catalog</c>; types come from <c>format_type</c>.</summary>
public sealed class PostgreSqlSchemaIntrospector : SchemaIntrospector
{
    /// <inheritdoc />
    public override async ValueTask<Result> CheckLogicalBackupAsync(Database db, string table, string? schema, CancellationToken ct)
    {
        var target = db.Provider.Dialect.QuoteTable(table, schema);
        var issues = await db.SqlQueryAsync<string>(
            $"SELECT CASE WHEN c.relrowsecurity OR c.relforcerowsecurity OR EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid) THEN 'row security' ELSE 'partial or expression indexes' END " +
            $"FROM pg_class c WHERE c.oid = to_regclass({target}) AND (c.relrowsecurity OR c.relforcerowsecurity OR EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid) " +
            $"OR EXISTS (SELECT 1 FROM pg_index i WHERE i.indrelid = c.oid AND (i.indpred IS NOT NULL OR i.indexprs IS NOT NULL)))", SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (issues.IsFailure) return issues.Error!;
        return issues.Value!.Count == 0 ? Result.Success() : CL.Data.Errors.DataErrors.Unsupported($"Use a native backup for {target}, which has {issues.Value[0]}.");
    }

    /// <inheritdoc />
    public override async ValueTask<Result<TableSchema?>> ReadTableAsync(Database db, string table, string? schema = null, CancellationToken ct = default)
    {
        var ns = SchemaOf(db, schema) ?? "public";

        // Read the table comment with the columns to avoid a separate server round trip. A left join
        // preserves existing tables with no columns (valid PostgreSQL tables).
        Dictionary<string, string> options = [];
        var columns = await db.SqlReadAsync(
            $"SELECT a.attname, format_type(a.atttypid, a.atttypmod), NOT a.attnotnull, pg_get_expr(d.adbin, d.adrelid), a.attidentity::text, " +
            $"col_description(c.oid, a.attnum), obj_description(c.oid, 'pg_class'), c.relpersistence::text, ts.spcname, " +
            $"(SELECT option_value FROM pg_options_to_table(c.reloptions) WHERE option_name = 'fillfactor') FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace " +
            $"LEFT JOIN pg_tablespace ts ON ts.oid = c.reltablespace " +
            $"LEFT JOIN pg_attribute a ON c.oid = a.attrelid AND a.attnum > 0 AND NOT a.attisdropped " +
            $"LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum " +
            $"WHERE n.nspname = {ns} AND c.relname = {table} AND c.relkind IN ('r', 'p') ORDER BY a.attnum",
            r =>
            {
                if (Text(r, 7) == "u") options[PostgreSqlTableOptions.Unlogged] = "true";
                if (Text(r, 8) is { } space) options[PostgreSqlTableOptions.Tablespace] = space;
                if (Text(r, 9) is { } fill) options[PostgreSqlTableOptions.FillFactor] = fill;
                var comment = Text(r, 6);
                if (r.IsDBNull(0)) return (Column: (ColumnSchema?)null, Comment: comment);
                var defaultSql = Text(r, 3);
                var identity = Text(r, 4) is "a" or "d" || (defaultSql?.StartsWith("nextval(", StringComparison.Ordinal) ?? false);
                return (Column: (ColumnSchema?)new ColumnSchema(Text(r, 0)!, db.Provider.NormalizeStoreType(Text(r, 1)!), Number(r, 2) != 0, identity,
                    identity ? null : defaultSql) { Comment = Text(r, 5) }, Comment: comment);
            }, SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (columns.IsFailure) return columns.Error!;
        if (columns.Value!.Count == 0) return (TableSchema?)null;

        var indexes = await db.SqlReadAsync(
            $"SELECT i.relname, ix.indisunique, ix.indisprimary, k.ord, a.attname, COALESCE(ix.indoption[(k.ord - 1)::int] & 1, 0), k.ord > ix.indnkeyatts, " +
            $"EXISTS (SELECT 1 FROM pg_constraint c WHERE c.conindid = ix.indexrelid AND c.contype IN ('u', 'x')) " +
            $"FROM pg_index ix JOIN pg_class t ON t.oid = ix.indrelid JOIN pg_namespace n ON n.oid = t.relnamespace " +
            $"JOIN pg_class i ON i.oid = ix.indexrelid " +
            $"CROSS JOIN LATERAL unnest(ix.indkey::int2[]) WITH ORDINALITY AS k(attnum, ord) " +
            $"JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = k.attnum " +
            // Only what the model can describe: a plain b-tree over columns. A partial, expression, GIN/GiST/BRIN/hash or
            // invalid index is left out, so table sync neither drops it nor mistakes it for a declared index.
            $"WHERE n.nspname = {ns} AND t.relname = {table} AND ix.indpred IS NULL AND ix.indexprs IS NULL AND ix.indisvalid " +
            $"AND i.relam = (SELECT oid FROM pg_am WHERE amname = 'btree') ORDER BY i.relname, k.ord",
            r => (Primary: Number(r, 2) != 0, Constraint: Number(r, 7) != 0,
                Row: new IndexColumnRow(Text(r, 0)!, Number(r, 1) != 0, (int)Number(r, 3), Text(r, 4)!, Number(r, 5) != 0, Number(r, 6) != 0)), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (indexes.IsFailure) return indexes.Error!;
        var constraints = indexes.Value!.Where(i => i.Constraint).Select(i => i.Row.Index).ToHashSet(StringComparer.Ordinal);

        var unmanaged = await db.SqlReadAsync(
            $"SELECT i.relname, CASE WHEN NOT ix.indisvalid THEN 'invalid' WHEN ix.indpred IS NOT NULL THEN 'partial' WHEN ix.indexprs IS NOT NULL THEN 'expression' ELSE am.amname::text END " +
            $"FROM pg_index ix JOIN pg_class t ON t.oid = ix.indrelid JOIN pg_namespace n ON n.oid = t.relnamespace " +
            $"JOIN pg_class i ON i.oid = ix.indexrelid JOIN pg_am am ON am.oid = i.relam " +
            $"WHERE n.nspname = {ns} AND t.relname = {table} AND (ix.indpred IS NOT NULL OR ix.indexprs IS NOT NULL OR NOT ix.indisvalid OR am.amname <> 'btree') ORDER BY i.relname",
            r => new UnmanagedIndex(Text(r, 0)!, Text(r, 1)!), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (unmanaged.IsFailure) return unmanaged.Error!;

        var foreignKeys = await db.SqlReadAsync(
            $"SELECT con.conname, k.ord, a.attname, rt.relname, rn.nspname, ra.attname, con.confdeltype::text, con.confupdtype::text " +
            $"FROM pg_constraint con JOIN pg_class t ON t.oid = con.conrelid JOIN pg_namespace n ON n.oid = t.relnamespace " +
            $"JOIN pg_class rt ON rt.oid = con.confrelid JOIN pg_namespace rn ON rn.oid = rt.relnamespace " +
            $"CROSS JOIN LATERAL unnest(con.conkey, con.confkey) WITH ORDINALITY AS k(col, refcol, ord) " +
            $"JOIN pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = k.col " +
            $"JOIN pg_attribute ra ON ra.attrelid = con.confrelid AND ra.attnum = k.refcol " +
            $"WHERE con.contype = 'f' AND n.nspname = {ns} AND t.relname = {table}",
            r => new ForeignKeyColumnRow(Text(r, 0)!, (int)Number(r, 1), Text(r, 2)!, Text(r, 3)!, Text(r, 4), Text(r, 5)!,
                Action(Text(r, 6)), Action(Text(r, 7))), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (foreignKeys.IsFailure) return foreignKeys.Error!;

        return new TableSchema(table, ns, columns.Value!.Where(c => c.Column is not null).Select(c => c.Column!).ToArray(),
            indexes.Value!.Where(i => i.Primary && !i.Row.Included).OrderBy(i => i.Row.Ordinal).Select(i => i.Row.Column).ToArray())
        {
            Indexes = BuildIndexes(indexes.Value!.Where(i => !i.Primary).Select(i => i.Row))
                .Select(i => constraints.Contains(i.Name) ? i with { UniqueConstraint = true } : i).ToArray(),
            UnmanagedIndexes = unmanaged.Value!,
            ForeignKeys = BuildForeignKeys(foreignKeys.Value!),
            Comment = columns.Value![0].Comment,
            Options = options,
        };
    }

    /// <inheritdoc />
    public override async ValueTask<Result<IReadOnlyList<string>>> ListTablesAsync(Database db, string? schema = null, CancellationToken ct = default)
    {
        var ns = SchemaOf(db, schema) ?? "public";
        var tables = await db.SqlQueryAsync<string>($"SELECT tablename::text FROM pg_tables WHERE schemaname = {ns} ORDER BY tablename", SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        return tables.IsFailure ? tables.Error! : tables.Value!;
    }

    // pg_constraint action codes.
    private static ForeignKeyAction Action(string? code) => code switch
    {
        "c" => ForeignKeyAction.Cascade,
        "n" => ForeignKeyAction.SetNull,
        "d" => ForeignKeyAction.SetDefault,
        "a" => ForeignKeyAction.NoAction,
        _ => ForeignKeyAction.Restrict,
    };
}
