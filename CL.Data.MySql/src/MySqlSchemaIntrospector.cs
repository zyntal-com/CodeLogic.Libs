using System.Text;
using System.Text.RegularExpressions;
using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.MySql;

/// <summary>Reads MySQL tables from <c>information_schema</c> (the current database unless a schema is given).</summary>
public sealed partial class MySqlSchemaIntrospector : SchemaIntrospector
{
    /// <summary>
    /// <c>COLUMN_DEFAULT</c> as SQL. MySQL reports a literal default as its bare value (<c>DEFAULT ''</c> as an empty
    /// string, <c>DEFAULT 'a'</c> as <c>a</c>, an empty binary default as <c>0x</c>), which is not valid after
    /// <c>DEFAULT</c>. An expression default (<c>EXTRA</c> holds <c>DEFAULT_GENERATED</c>) is reported as its text with
    /// quotes and backslashes escaped.
    /// </summary>
    internal static string? DefaultSql(string? value, string? extra, string columnType)
    {
        if (value is null) return null;
        if (extra?.Contains("DEFAULT_GENERATED", StringComparison.OrdinalIgnoreCase) == true)
        {
            var expression = new StringBuilder(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] == '\\' && i + 1 < value.Length && value[i + 1] is '\'' or '\\') i++;   // information_schema's escapes
                expression.Append(value[i]);
            }
            // The introducer names the character set of the session that declared the default; the connection's is utf8mb4.
            var text = expression.ToString().Replace("_utf8mb4'", "'", StringComparison.OrdinalIgnoreCase);
            return CurrentTimestamp().IsMatch(text) ? text : "(" + text + ")";
        }
        if (Numeric().IsMatch(columnType) && Number().IsMatch(value)) return value;
        if (columnType.StartsWith("bit", StringComparison.OrdinalIgnoreCase) && BitLiteral().IsMatch(value)) return value;
        if (columnType.Contains("binary", StringComparison.OrdinalIgnoreCase) && HexLiteral().IsMatch(value)) return value.Length == 2 ? "''" : value;
        return "'" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    [GeneratedRegex(@"^CURRENT_TIMESTAMP(?:\(\d?\))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CurrentTimestamp();

    [GeneratedRegex(@"^(?:tinyint|smallint|mediumint|int|integer|bigint|decimal|numeric|float|double|real|year)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Numeric();

    [GeneratedRegex(@"^-?\d+(?:\.\d+)?(?:e[+-]?\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    // EXTRA: "on update CURRENT_TIMESTAMP(6)", possibly after DEFAULT_GENERATED (MariaDB: "on update current_timestamp(6)").
    [GeneratedRegex(@"on update (current_timestamp(?:\(\d?\))?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnUpdate();

    [GeneratedRegex(@"^b'[01]*'$", RegexOptions.CultureInvariant)]
    private static partial Regex BitLiteral();

    [GeneratedRegex(@"^0x[0-9a-f]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HexLiteral();


    /// <inheritdoc />
    public override async ValueTask<Result> CheckLogicalBackupAsync(Database db, string table, string? schema, CancellationToken ct)
    {
        var indexes = await db.SqlQueryAsync<string>(
            $"SELECT INDEX_NAME FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = COALESCE({schema}, DATABASE()) AND TABLE_NAME = {table} AND (SUB_PART IS NOT NULL OR COLUMN_NAME IS NULL OR INDEX_TYPE <> 'BTREE') LIMIT 1",
            SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (indexes.IsFailure) return indexes.Error!;
        return indexes.Value!.Count == 0 ? Result.Success() : CL.Data.Errors.DataErrors.Unsupported($"Use a native backup for '{table}', which has an unsupported index (prefix, functional, or non-BTREE) '{indexes.Value[0]}'.");
    }

    /// <inheritdoc />
    public override async ValueTask<Result<TableSchema?>> ReadTableAsync(Database db, string table, string? schema = null, CancellationToken ct = default)
    {
        // Fetch the current database and table metadata together. The left join still returns the database name
        // when a table is missing, so a missing table and a connection without a database stay distinct outcomes.
        var info = await db.SqlReadAsync(
            $"SELECT COALESCE({schema}, DATABASE()), t.TABLE_NAME, t.ENGINE, t.TABLE_COLLATION, t.TABLE_COMMENT, t.ROW_FORMAT, VERSION() " +
            $"FROM (SELECT 1) AS cl_current LEFT JOIN information_schema.TABLES t " +
            $"ON t.TABLE_SCHEMA = COALESCE({schema}, DATABASE()) AND t.TABLE_NAME = {table} AND t.TABLE_TYPE = 'BASE TABLE'",
            static r => (Database: Text(r, 0), Table: Text(r, 1), Engine: Text(r, 2), Collation: Text(r, 3), Comment: Text(r, 4), RowFormat: Text(r, 5), Version: Text(r, 6)),
            SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (info.IsFailure) return info.Error!;
        var metadata = info.Value![0];
        // MariaDB reports a default as SQL already; MySQL reports the bare value of a literal.
        var mariaDb = metadata.Version?.Contains("MariaDB", StringComparison.OrdinalIgnoreCase) == true;
        if (metadata.Database is not { } name) return CL.Data.Errors.DataErrors.Validation("The connection has no current database.");
        if (metadata.Table is null) return (TableSchema?)null;

        var columns = await db.SqlReadAsync(
            $"SELECT COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, COLUMN_DEFAULT, EXTRA, COLUMN_COMMENT, COLLATION_NAME, CHARACTER_SET_NAME FROM information_schema.COLUMNS " +
            $"WHERE TABLE_SCHEMA = {name} AND TABLE_NAME = {table} ORDER BY ORDINAL_POSITION",
            r => new ColumnSchema(Text(r, 0)!, db.Provider.NormalizeStoreType(Text(r, 1)!), Text(r, 2) == "YES",
                (Text(r, 4) ?? "").Contains("auto_increment", StringComparison.OrdinalIgnoreCase),
                mariaDb ? Text(r, 3) : DefaultSql(Text(r, 3), Text(r, 4), Text(r, 1)!))
            {
                Comment = Text(r, 5) is { Length: > 0 } comment ? comment : null,
                OnUpdateSql = OnUpdate().Match(Text(r, 4) ?? "") is { Success: true } onUpdate ? onUpdate.Groups[1].Value.ToUpperInvariant() : null,
                Collation = Text(r, 6),
                CharacterSet = Text(r, 7),
            }, SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (columns.IsFailure) return columns.Error!;

        var statistics = await db.SqlReadAsync(
            $"SELECT INDEX_NAME, NON_UNIQUE, SEQ_IN_INDEX, COLUMN_NAME, COLLATION FROM information_schema.STATISTICS " +
            $"WHERE TABLE_SCHEMA = {name} AND TABLE_NAME = {table} AND COLUMN_NAME IS NOT NULL ORDER BY INDEX_NAME, SEQ_IN_INDEX",
            r => new IndexColumnRow(Text(r, 0)!, Number(r, 1) == 0, (int)Number(r, 2), Text(r, 3)!, Text(r, 4) == "D", false), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (statistics.IsFailure) return statistics.Error!;

        // Indexes the model cannot describe (FULLTEXT, SPATIAL, a key on a column prefix or on an expression) are not
        // reported: table sync would otherwise see a plain index it does not know and drop it, and a restore would
        // recreate it as something else.
        var unmanaged = await db.SqlReadAsync(
            $"SELECT DISTINCT INDEX_NAME, CASE WHEN INDEX_TYPE = 'FULLTEXT' THEN 'fulltext' WHEN INDEX_TYPE = 'SPATIAL' THEN 'spatial' " +
            $"WHEN COLUMN_NAME IS NULL THEN 'expression' ELSE 'prefix' END FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = {name} AND TABLE_NAME = {table} " +
            $"AND (INDEX_TYPE IN ('FULLTEXT', 'SPATIAL') OR SUB_PART IS NOT NULL OR COLUMN_NAME IS NULL)",
            r => new UnmanagedIndex(Text(r, 0)!, Text(r, 1)!), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (unmanaged.IsFailure) return unmanaged.Error!;
        var skipped = unmanaged.Value!.Select(u => u.Name).ToHashSet(StringComparer.Ordinal);

        var foreignKeys = await db.SqlReadAsync(
            $"SELECT k.CONSTRAINT_NAME, k.ORDINAL_POSITION, k.COLUMN_NAME, k.REFERENCED_TABLE_NAME, k.REFERENCED_TABLE_SCHEMA, k.REFERENCED_COLUMN_NAME, " +
            $"r.DELETE_RULE, r.UPDATE_RULE FROM information_schema.KEY_COLUMN_USAGE k " +
            $"JOIN information_schema.REFERENTIAL_CONSTRAINTS r ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME AND r.TABLE_NAME = k.TABLE_NAME " +
            $"WHERE k.TABLE_SCHEMA = {name} AND k.TABLE_NAME = {table} AND k.REFERENCED_TABLE_NAME IS NOT NULL",
            r => new ForeignKeyColumnRow(Text(r, 0)!, (int)Number(r, 1), Text(r, 2)!, Text(r, 3)!,
                string.Equals(Text(r, 4), name, StringComparison.Ordinal) ? null : Text(r, 4),
                Text(r, 5)!, ParseAction(Text(r, 6)), ParseAction(Text(r, 7))), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (foreignKeys.IsFailure) return foreignKeys.Error!;

        var (_, _, engine, collation, tableComment, rowFormat, _) = metadata;
        Dictionary<string, string> options = [];
        if (engine is not null) options["engine"] = engine;
        if (rowFormat is not null) options["row_format"] = rowFormat;
        if (collation is not null)
        {
            options["collation"] = collation;
            options["charset"] = collation.Split('_')[0];
        }

        return new TableSchema(table, schema, columns.Value!,
            statistics.Value!.Where(s => s.Index == "PRIMARY").OrderBy(s => s.Ordinal).Select(s => s.Column).ToArray())
        {
            Indexes = BuildIndexes(statistics.Value!.Where(s => s.Index != "PRIMARY" && !skipped.Contains(s.Index))),
            UnmanagedIndexes = unmanaged.Value!.DistinctBy(u => u.Name).ToArray(),
            ForeignKeys = BuildForeignKeys(foreignKeys.Value!),
            Options = options,
            Comment = tableComment is { Length: > 0 } ? tableComment : null,
        };
    }

    /// <inheritdoc />
    public override async ValueTask<Result<IReadOnlyList<string>>> ListTablesAsync(Database db, string? schema = null, CancellationToken ct = default)
    {
        var tables = await db.SqlReadAsync(
            $"SELECT COALESCE({schema}, DATABASE()), t.TABLE_NAME FROM (SELECT 1) AS cl_current LEFT JOIN information_schema.TABLES t " +
            $"ON t.TABLE_SCHEMA = COALESCE({schema}, DATABASE()) AND t.TABLE_TYPE = 'BASE TABLE' ORDER BY t.TABLE_NAME",
            static r => (Database: Text(r, 0), Table: Text(r, 1)), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (tables.IsFailure) return tables.Error!;
        if (tables.Value![0].Database is null) return CL.Data.Errors.DataErrors.Validation("The connection has no current database.");
        return tables.Value.Where(t => t.Table is not null).Select(t => t.Table!).ToArray();
    }
}
