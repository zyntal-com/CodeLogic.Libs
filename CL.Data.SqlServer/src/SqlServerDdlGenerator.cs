using CL.Data.Schema;
using CL.Data.Sql;

namespace CL.Data.SqlServer;

/// <summary>
/// SQL Server DDL: <c>IDENTITY(1,1)</c>, <c>ADD</c> without <c>COLUMN</c>, single-statement <c>ALTER COLUMN</c>,
/// <c>sp_rename</c>, <c>DROP INDEX ... ON</c>, default constraints dropped before their column, and the
/// <c>[SqlServerTable]</c> options (<c>ON filegroup</c>, <c>DATA_COMPRESSION</c>) when a table is created.
/// </summary>
public sealed class SqlServerDdlGenerator(SqlDialect dialect) : DdlGenerator(dialect)
{
    /// <inheritdoc />
    protected override string TableSuffix(TableSchema table)
    {
        var suffix = "";
        if (table.Options.TryGetValue(SqlServerTableOptions.FileGroup, out var fileGroup) && fileGroup.Length > 0)
            suffix += " ON " + Q(fileGroup);
        if (table.Options.TryGetValue(SqlServerTableOptions.DataCompression, out var compression))
        {
            var mode = compression.Trim().ToUpperInvariant();
            if (mode is not ("NONE" or "ROW" or "PAGE")) throw new SqlRenderException("SQL Server data compression must be NONE, ROW or PAGE.");
            suffix += " WITH (DATA_COMPRESSION = " + mode + ")";
        }
        return suffix;
    }

    /// <inheritdoc />
    protected override string IdentityClause(ColumnSchema column) =>
        FormattableString.Invariant($" IDENTITY({column.IdentitySeed ?? 1},{column.IdentityIncrement ?? 1})");

    /// <inheritdoc />
    public override string? IdentityHighWaterSql(TableSchema table)
    {
        if (!table.Columns.Any(c => c.Identity)) return null;
        var name = $"N'{Escape(Table(table.Name, table.Schema))}'";
        // An empty, freshly reseeded table has no last_value. IDENT_CURRENT is then its next value.
        return $"SELECT CASE WHEN last_value IS NOT NULL THEN CONVERT(bigint, last_value) " +
            $"WHEN IDENT_CURRENT({name}) <> CONVERT(decimal(38,0), seed_value) THEN IDENT_CURRENT({name}) - CONVERT(decimal(38,0), increment_value) END " +
            $"FROM sys.identity_columns WHERE object_id = OBJECT_ID({name}, 'U')";
    }

    /// <inheritdoc />
    public override IReadOnlyList<string> IdentityInsertTeardown(TableSchema table, long? highWater)
    {
        if (highWater is not { } mark) return IdentityInsertTeardown(table);
        var target = Table(table.Name, table.Schema);
        var step = table.Columns.Single(c => c.Identity).IdentityIncrement ?? 1;
        // A newly created empty table issues the reseed value itself on the first insert.
        var reseed = $"DBCC CHECKIDENT (N'{Escape(target)}', RESEED, ";
        return [.. IdentityInsertTeardown(table), FormattableString.Invariant(
            $"IF EXISTS (SELECT 1 FROM {target}) {reseed}{mark}) WITH NO_INFOMSGS ELSE {reseed}{(decimal)mark + step}) WITH NO_INFOMSGS")];
    }

    /// <inheritdoc />
    public override IReadOnlyList<string> IdentityInsertSetup(TableSchema table) => [$"SET IDENTITY_INSERT {Table(table.Name, table.Schema)} ON"];

    /// <inheritdoc />
    public override IReadOnlyList<string> IdentityInsertTeardown(TableSchema table) => [$"SET IDENTITY_INSERT {Table(table.Name, table.Schema)} OFF"];

    /// <inheritdoc />
    protected override string AddColumnKeyword => "ADD";

    /// <summary>JSON columns (<c>nvarchar(max)</c>) get <c>CHECK (ISJSON(col) = 1)</c>, so invalid JSON is rejected like on the 4.x library.</summary>
    protected override string ColumnDefinition(ColumnSchema column, TableSchema? table)
    {
        if (column.Collation is { } name) ValidateCollation(name);
        string definition;
        if (column.Sparse == true)
        {
            ValidateSparse(column);
            definition = $"{Q(column.Name)} {column.StoreType}";
            if (column.Collation is { } collation) definition += $" COLLATE {collation}";
            definition += " SPARSE NULL";
        }
        else definition = base.ColumnDefinition(column, table);
        return column.Json ? $"{definition} CHECK (ISJSON({Q(column.Name)}) = 1)" : definition;
    }

    private static void ValidateCollation(string name)
    {
        if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new SqlRenderException("SQL Server collation names must contain only letters, digits and underscores.");
    }

    private static void ValidateSparse(ColumnSchema column)
    {
        if (!column.Nullable || column.Identity || column.DefaultSql is not null)
            throw new SqlRenderException("SQL Server sparse columns must be nullable and cannot have an identity or default.");
    }

    /// <inheritdoc />
    protected override string BinaryLiteral(string hex) => "0x" + hex;

    /// <inheritdoc />
    protected override string ImplicitDefault(ColumnSchema column) =>
        column.StoreType.StartsWith("bool", StringComparison.Ordinal) ? "0"
        : IsBinary(column) ? "0x"   // there is no implicit conversion from text (error 257)
        : base.ImplicitDefault(column);

    private static bool IsBinary(ColumnSchema column) =>
        column.StoreType.StartsWith("varbinary", StringComparison.OrdinalIgnoreCase) || column.StoreType.StartsWith("binary", StringComparison.OrdinalIgnoreCase)
        || column.StoreType.Equals("image", StringComparison.OrdinalIgnoreCase);

    /// <summary>A NULL is bound as text, which a binary column refuses (error 257) unless it is converted explicitly.</summary>
    public override string RestoreValue(ColumnSchema column, string parameter) =>
        IsBinary(column) ? $"CAST({parameter} AS varbinary(max))" : parameter;

    /// <inheritdoc />
    protected override IReadOnlyList<string> AlterColumn(AlterColumnChange change)
    {
        var from = change.From;
        var to = change.To;
        var prefix = $"ALTER TABLE {Table(change.Table, change.Schema)} ALTER COLUMN {Q(to.Name)}";
        List<string> statements = [];
        var sparse = to.Sparse ?? from.Sparse;
        if (sparse == true) ValidateSparse(to);
        if (from.Sparse == true && sparse == false) statements.Add(prefix + " DROP SPARSE");
        if (!string.Equals(from.StoreType, to.StoreType, StringComparison.OrdinalIgnoreCase) || from.Nullable != to.Nullable ||
            (to.Collation is not null && !string.Equals(from.Collation, to.Collation, StringComparison.OrdinalIgnoreCase)))
        {
            // A character column's existing collation remains valid only on a character target.
            var targetType = to.StoreType;
            var character = targetType.StartsWith("char", StringComparison.OrdinalIgnoreCase) || targetType.StartsWith("varchar", StringComparison.OrdinalIgnoreCase)
                || targetType.StartsWith("nchar", StringComparison.OrdinalIgnoreCase) || targetType.StartsWith("nvarchar", StringComparison.OrdinalIgnoreCase)
                || targetType.Equals("text", StringComparison.OrdinalIgnoreCase) || targetType.Equals("ntext", StringComparison.OrdinalIgnoreCase);
            var collation = to.Collation ?? (character ? from.Collation : null);
            if (collation is not null) ValidateCollation(collation);
            var typeChanged = $"{prefix} {to.StoreType}" + (collation is null ? "" : $" COLLATE {collation}");
            var alter = typeChanged + (to.Nullable ? " NULL" : " NOT NULL") + (from.Sparse == true && sparse == true ? " SPARSE" : "");
            // A JSON column's ISJSON check depends on the column: SQL Server refuses to change the type or collation
            // (error 5074) until it is dropped. A nullability change alone is allowed. The check comes back when the
            // column is still JSON. Only a column that is, or was stored like, a JSON column can have one.
            if ((to.Json || from.StoreType.Equals("nvarchar(max)", StringComparison.OrdinalIgnoreCase)) &&
                (!string.Equals(from.StoreType, to.StoreType, StringComparison.OrdinalIgnoreCase) || !string.Equals(from.Collation, collation, StringComparison.OrdinalIgnoreCase)))
            {
                var table = Table(change.Table, change.Schema);
                alter = $"{DropColumnChecks(table, to.Name, " AND cc.definition LIKE N'(isjson(%'")} {alter};" +
                        (to.Json ? $" IF @ck <> N'' ALTER TABLE {table} ADD CHECK (ISJSON({Q(to.Name)}) = 1);" : "");
            }
            statements.Add(alter);
        }
        if (from.Sparse != true && to.Sparse == true) statements.Add(prefix + " ADD SPARSE");
        return statements;
    }

    /// <inheritdoc />
    protected override string RenameColumn(RenameColumnChange change)
    {
        // The object path is quoted part by part, so names holding dots or brackets resolve to the right column.
        var path = Table(change.Table, change.Schema) + "." + Q(change.From);
        return $"EXEC sp_rename N'{Escape(path)}', N'{Escape(change.To)}', N'COLUMN'";
    }

    /// <inheritdoc />
    protected override IReadOnlyList<string> DropColumn(DropColumnChange change)
    {
        // A column with a default constraint cannot be dropped until the constraint is.
        // The constraint name comes from the catalog and goes through QUOTENAME, so a name holding ] cannot break out.
        var table = Table(change.Table, change.Schema);
        return
        [
            $"DECLARE @df sysname = (SELECT dc.name FROM sys.default_constraints dc JOIN sys.columns c ON c.default_object_id = dc.object_id " +
            $"WHERE dc.parent_object_id = OBJECT_ID(N'{Escape(table)}') AND c.name = N'{Escape(change.Column)}'); " +
            // EXEC(...) takes only literals and variables, so the statement is built in a variable first.
            $"IF @df IS NOT NULL BEGIN DECLARE @dropdf nvarchar(max) = N'ALTER TABLE {Escape(table)} DROP CONSTRAINT ' + QUOTENAME(@df); EXEC sp_executesql @dropdf; END",
            // So do the column's own check constraints (a JSON column's unnamed ISJSON check): error 5074 otherwise.
            DropColumnChecks(table, change.Column, ""),
            $"ALTER TABLE {table} DROP COLUMN {Q(change.Column)}",
        ];
    }

    /// <summary>
    /// A batch that drops the check constraints declared on one column (column-level ones: a table-level check stays and
    /// keeps blocking the change). <c>@ck</c> holds the statements it ran, empty when there were none. The constraint names
    /// come from the catalog and go through QUOTENAME.
    /// </summary>
    private static string DropColumnChecks(string table, string column, string filter) =>
        $"DECLARE @ck nvarchar(max) = N''; SELECT @ck = @ck + N'ALTER TABLE {Escape(table)} DROP CONSTRAINT ' + QUOTENAME(cc.name) + N'; ' " +
        $"FROM sys.check_constraints cc JOIN sys.columns c ON c.object_id = cc.parent_object_id AND c.column_id = cc.parent_column_id " +
        $"WHERE cc.parent_object_id = OBJECT_ID(N'{Escape(table)}') AND c.name = N'{Escape(column)}'{filter}; IF @ck <> N'' EXEC sp_executesql @ck;";

    /// <summary><c>rowversion</c> columns are filled by the server and refuse an inserted value (error 273).</summary>
    public override bool Insertable(ColumnSchema column) => column.StoreType is not ("rowversion" or "timestamp");

    /// <summary>
    /// A unique index over nullable columns is filtered (<c>WHERE col IS NOT NULL</c>): SQL Server otherwise treats NULLs
    /// as equal and allows one row without a value, unlike the other providers.
    /// </summary>
    protected override string CreateIndex(string table, string? schema, IndexSchema index)
    {
        if (index.UniqueConstraint) return $"ALTER TABLE {Table(table, schema)} ADD CONSTRAINT {Q(index.Name)} UNIQUE ({IndexKey(index)})";
        var sql = base.CreateIndex(table, schema, index);
        if (!index.Unique || index.NullableColumns.Count == 0) return sql;
        // A declared filter comes first (the base wrote it); the NULL filter is added to it.
        return sql + (index.Filter is null ? " WHERE " : " AND ") + string.Join(" AND ", index.NullableColumns.Select(c => Q(c) + " IS NOT NULL"));
    }

    /// <inheritdoc/>
    protected override string DropIndex(DropIndexChange change) => $"DROP INDEX {Q(change.Name)} ON {Table(change.Table, change.Schema)}";

    /// <inheritdoc />
    protected override string Action(ForeignKeyAction action) =>
        action == ForeignKeyAction.Restrict ? "NO ACTION" : base.Action(action);   // SQL Server has no RESTRICT

    private static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}

/// <summary>Table options of SQL Server tables, from <c>[SqlServerTable]</c>.</summary>
internal static class SqlServerTableOptions
{
    public const string FileGroup = "filegroup";
    public const string DataCompression = "data_compression";

    public static IReadOnlyDictionary<string, string> For(CL.Data.Mapping.EntityMap map)
    {
        var result = new Dictionary<string, string>();
        if (map.Hint<SqlServerTableAttribute>() is not { } hint) return result;
        if (!string.IsNullOrWhiteSpace(hint.FileGroup)) result[FileGroup] = hint.FileGroup;
        // Invalid explicitly configured values must fail rather than silently changing the requested table shape.
        var compression = hint.DataCompression?.Trim().ToUpperInvariant();
        if (compression is not null)
        {
            if (compression is not ("NONE" or "ROW" or "PAGE")) throw new SqlRenderException("SQL Server data compression must be NONE, ROW or PAGE.");
            result[DataCompression] = compression;
        }
        return result;
    }
}
