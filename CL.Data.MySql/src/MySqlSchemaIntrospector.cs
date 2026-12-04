using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.MySql;

/// <summary>Reads MySQL tables from <c>information_schema</c> (the current database unless a schema is given).</summary>
public sealed class MySqlSchemaIntrospector : SchemaIntrospector
{
    /// <inheritdoc />
    public override async ValueTask<Result<TableSchema?>> ReadTableAsync(Database db, string table, string? schema = null, CancellationToken ct = default)
    {
        // Fetch the current database and table metadata together. The left join still returns the database name
        // when a table is missing, so a missing table and a connection without a database stay distinct outcomes.
        var info = await db.SqlReadAsync(
            $"SELECT COALESCE({schema}, DATABASE()), t.TABLE_NAME, t.ENGINE, t.TABLE_COLLATION, t.TABLE_COMMENT, t.ROW_FORMAT " +
            $"FROM (SELECT 1) AS cl_current LEFT JOIN information_schema.TABLES t " +
            $"ON t.TABLE_SCHEMA = COALESCE({schema}, DATABASE()) AND t.TABLE_NAME = {table} AND t.TABLE_TYPE = 'BASE TABLE'",
            static r => (Database: Text(r, 0), Table: Text(r, 1), Engine: Text(r, 2), Collation: Text(r, 3), Comment: Text(r, 4), RowFormat: Text(r, 5)),
            SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (info.IsFailure) return info.Error!;
        var metadata = info.Value![0];
        if (metadata.Database is not { } name) return CL.Data.Errors.DataErrors.Validation("The connection has no current database.");
        if (metadata.Table is null) return (TableSchema?)null;

        var columns = await db.SqlReadAsync(
            $"SELECT COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, COLUMN_DEFAULT, EXTRA, COLUMN_COMMENT, COLLATION_NAME, CHARACTER_SET_NAME FROM information_schema.COLUMNS " +
            $"WHERE TABLE_SCHEMA = {name} AND TABLE_NAME = {table} ORDER BY ORDINAL_POSITION",
            r => new ColumnSchema(Text(r, 0)!, db.Provider.NormalizeStoreType(Text(r, 1)!), Text(r, 2) == "YES",
                (Text(r, 4) ?? "").Contains("auto_increment", StringComparison.OrdinalIgnoreCase), Text(r, 3))
            {
                Comment = Text(r, 5) is { Length: > 0 } comment ? comment : null,
                Collation = Text(r, 6),
                CharacterSet = Text(r, 7),
            }, SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (columns.IsFailure) return columns.Error!;

        var statistics = await db.SqlReadAsync(
            $"SELECT INDEX_NAME, NON_UNIQUE, SEQ_IN_INDEX, COLUMN_NAME, COLLATION FROM information_schema.STATISTICS " +
            $"WHERE TABLE_SCHEMA = {name} AND TABLE_NAME = {table} AND COLUMN_NAME IS NOT NULL ORDER BY INDEX_NAME, SEQ_IN_INDEX",
            r => new IndexColumnRow(Text(r, 0)!, Number(r, 1) == 0, (int)Number(r, 2), Text(r, 3)!, Text(r, 4) == "D", false), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (statistics.IsFailure) return statistics.Error!;

        var foreignKeys = await db.SqlReadAsync(
            $"SELECT k.CONSTRAINT_NAME, k.ORDINAL_POSITION, k.COLUMN_NAME, k.REFERENCED_TABLE_NAME, k.REFERENCED_TABLE_SCHEMA, k.REFERENCED_COLUMN_NAME, " +
            $"r.DELETE_RULE, r.UPDATE_RULE FROM information_schema.KEY_COLUMN_USAGE k " +
            $"JOIN information_schema.REFERENTIAL_CONSTRAINTS r ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME AND r.TABLE_NAME = k.TABLE_NAME " +
            $"WHERE k.TABLE_SCHEMA = {name} AND k.TABLE_NAME = {table} AND k.REFERENCED_TABLE_NAME IS NOT NULL",
            r => new ForeignKeyColumnRow(Text(r, 0)!, (int)Number(r, 1), Text(r, 2)!, Text(r, 3)!,
                string.Equals(Text(r, 4), name, StringComparison.OrdinalIgnoreCase) ? null : Text(r, 4),
                Text(r, 5)!, ParseAction(Text(r, 6)), ParseAction(Text(r, 7))), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (foreignKeys.IsFailure) return foreignKeys.Error!;

        var (_, _, engine, collation, tableComment, rowFormat) = metadata;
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
            Indexes = BuildIndexes(statistics.Value!.Where(s => s.Index != "PRIMARY")),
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
