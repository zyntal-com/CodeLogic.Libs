using CL.Data.Configuration;
using CL.Data.Mapping;
using CL.Data.Schema;
using CL.Data.Sql;

namespace CL.Data.MySql;

/// <summary>MySQL DDL: <c>AUTO_INCREMENT</c>, <c>ENGINE</c>/<c>CHARSET</c>/<c>COLLATE</c> table options, <c>MODIFY COLUMN</c>,
/// <c>DROP INDEX ... ON</c>, <c>DROP FOREIGN KEY</c>; covering columns are appended to index keys.</summary>
public sealed class MySqlDdlGenerator(SqlDialect dialect) : DdlGenerator(dialect)
{
    /// <inheritdoc />
    protected override string IdentityClause(ColumnSchema column) => " AUTO_INCREMENT";

    /// <inheritdoc />
    public override bool TransactionalDdl => false;   // MySQL commits implicitly around DDL

    /// <inheritdoc />
    protected override bool SupportsInclude => false;

    /// <inheritdoc />
    protected override string CreateIndex(string table, string? schema, IndexSchema index)
    {
        if (index.Filter is not null) throw new SqlRenderException($"Index '{index.Name}': MySQL has no partial indexes.");
        if (!index.FullText) return base.CreateIndex(table, schema, index);
        return $"CREATE FULLTEXT INDEX {Q(index.Name)} ON {Table(table, schema)} ({string.Join(", ", index.Columns.Select(Q))})";
    }

    /// <inheritdoc />
    public override string? RenameTablesSql(IReadOnlyList<(string From, string To)> renames, string? schema) =>
        "RENAME TABLE " + string.Join(", ", renames.Select(r => $"{Dialect.QuoteTable(r.From, schema)} TO {Dialect.QuoteTable(r.To, schema)}"));

    /// <inheritdoc />
    public override SqlText? ReferencingTablesSql(string table, string? schema)
    {
        SqlText sql = $"SELECT DISTINCT TABLE_NAME FROM information_schema.KEY_COLUMN_USAGE WHERE REFERENCED_TABLE_SCHEMA = COALESCE({schema}, DATABASE()) AND REFERENCED_TABLE_NAME = {table}";
        return sql;
    }

    /// <inheritdoc />
    protected override string TableSuffix(TableSchema table)
    {
        var options = table.Options;
        var suffix = "";
        if (options.TryGetValue("engine", out var engine)) suffix += $" ENGINE={MySqlDdlToken.Checked(engine)}";
        if (options.TryGetValue("charset", out var charset)) suffix += $" DEFAULT CHARSET={MySqlDdlToken.Checked(charset)}";
        if (options.TryGetValue("collation", out var collation)) suffix += $" COLLATE={MySqlDdlToken.Checked(collation)}";
        if (options.TryGetValue("row_format", out var rowFormat)) suffix += $" ROW_FORMAT={MySqlDdlToken.Checked(rowFormat)}";
        return suffix;
    }

    /// <inheritdoc />
    protected override string ColumnDefinition(ColumnSchema column, TableSchema? table)
    {
        if (column.Collation is { } collation) MySqlDdlToken.Checked(collation);
        var definition = base.ColumnDefinition(column, table);
        if (column.OnUpdateSql is not { } onUpdate) return definition + CommentClause(column);
        if (!IsCurrentTimestamp(onUpdate)) throw new SqlRenderException($"Column '{column.Name}' has an ON UPDATE value other than CURRENT_TIMESTAMP.");
        return definition + " ON UPDATE " + onUpdate + CommentClause(column);
    }

    // Doubled quotes and backslashes end no literal, whether or not NO_BACKSLASH_ESCAPES is set.
    private static string CommentClause(ColumnSchema column) => column.Comment is { Length: > 0 } comment
        ? " COMMENT '" + comment.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal) + "'"
        : "";

    // CURRENT_TIMESTAMP, CURRENT_TIMESTAMP() or CURRENT_TIMESTAMP(0..6): the only ON UPDATE value MySQL has.
    private static bool IsCurrentTimestamp(string value)
    {
        const string name = "CURRENT_TIMESTAMP";
        if (!value.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return false;
        var rest = value.AsSpan(name.Length);
        return rest.Length == 0 || rest is "()" || (rest.Length == 3 && rest[0] == '(' && rest[1] is >= '0' and <= '6' && rest[2] == ')');
    }

    /// <inheritdoc />
    protected override string ColumnType(ColumnSchema column) => column.CharacterSet is { } charset
        ? $"{base.ColumnType(column)} CHARACTER SET {MySqlDdlToken.Checked(charset)}"
        : base.ColumnType(column);

    /// <inheritdoc />
    protected override string TextDefault(ColumnSchema column, string literal) =>
        column.Json || column.StoreType.Contains("text", StringComparison.OrdinalIgnoreCase) ? $"({literal})" : literal;   // only expression defaults

    /// <inheritdoc />
    protected override string ImplicitDefault(ColumnSchema column) =>
        column.Json || column.StoreType.Equals("json", StringComparison.OrdinalIgnoreCase)
            ? "('{}')"  // JSON requires a valid document, not an empty SQL string.
            : column.StoreType.Equals("time", StringComparison.OrdinalIgnoreCase) || column.StoreType.StartsWith("time(", StringComparison.OrdinalIgnoreCase)
            ? "'00:00:00'"
            : column.StoreType.Contains("text", StringComparison.OrdinalIgnoreCase) || column.StoreType.Contains("blob", StringComparison.OrdinalIgnoreCase)
            ? "('')"     // TEXT/BLOB/JSON take only expression defaults
            : base.ImplicitDefault(column);

    /// <summary>
    /// One ALTER TABLE per table for the column and index changes (ADD/MODIFY/DROP COLUMN, DROP/ADD INDEX as clauses of a
    /// single statement): MySQL copies the table for most column changes, so separate statements would rebuild a large
    /// table once per column, and an index dropped after the copy would have been rebuilt for nothing. Index-only changes
    /// become one in-place pass. NULL backfills run first; renames and foreign keys keep their own statements, in plan order.
    /// </summary>
    public override IReadOnlyList<string> GenerateAll(IReadOnlyList<SchemaChange> changes)
    {
        List<string> statements = [];
        List<string> backfills = [];
        List<string> clauses = [];
        string? table = null;

        void Flush()
        {
            if (clauses.Count > 0)
            {
                statements.AddRange(backfills);
                statements.Add($"ALTER TABLE {table} {string.Join(", ", clauses)}");
            }
            backfills.Clear();
            clauses.Clear();
            table = null;
        }

        foreach (var change in changes)
        {
            var clause = change switch
            {
                AddColumnChange add => $"{AddColumnKeyword} {ColumnDefinition(ColumnToAdd(add.Column), null)}",
                AlterColumnChange alter => $"MODIFY COLUMN {ColumnDefinition(AlteredColumn(alter), alter.Desired)}",
                DropColumnChange drop => $"DROP COLUMN {Q(drop.Column)}",
                DropIndexChange dropIndex => $"DROP INDEX {Q(dropIndex.Name)}",
                CreateIndexChange { Index.MatchedByName: true } => null,   // a statement of its own
                CreateIndexChange create => $"ADD {(create.Index.Unique ? "UNIQUE " : "")}INDEX {Q(create.Index.Name)} ({IndexKey(create.Index)})",
                _ => null,
            };
            var target = Table(change.Table, change.Schema);
            // A change that has to run in steps (new type, then NULLs replaced, then NOT NULL) cannot be a clause.
            if (change is AlterColumnChange steps && BackfillNulls(steps).Count > 0 && BackfillsAfterTypeChange(steps)) clause = null;
            if (clause is null || (table is not null && table != target))
                Flush();
            if (clause is null)
            {
                statements.AddRange(Generate(change));
                continue;
            }
            table = target;
            if (change is AlterColumnChange alterColumn)
                backfills.AddRange(BackfillNulls(alterColumn));
            clauses.Add(clause);
        }
        Flush();
        return statements;
    }

    /// <inheritdoc />
    protected override IReadOnlyList<string> AlterColumn(AlterColumnChange change) =>
        [$"ALTER TABLE {Table(change.Table, change.Schema)} MODIFY COLUMN {ColumnDefinition(AlteredColumn(change), change.Desired)}"];

    // MODIFY COLUMN restates the column definition. Keep an unmanaged character encoding when
    // the new type is still a character type.
    private static ColumnSchema AlteredColumn(AlterColumnChange change)
    {
        var to = change.To;
        var type = to.StoreType;
        // ON UPDATE CURRENT_TIMESTAMP is not part of a model: keep it while the column is still a timestamp.
        if (to.OnUpdateSql is null && change.From.OnUpdateSql is { } onUpdate
            && (type.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase) || type.StartsWith("datetime", StringComparison.OrdinalIgnoreCase)))
            to = to with { OnUpdateSql = onUpdate };
        // Nor are a comment or a default only the database declares: restating the column without them would drop them.
        if (to.Comment is null && change.From.Comment is { } comment) to = to with { Comment = comment };
        if (to.DefaultSql is null && !to.Identity && change.From.DefaultSql is { } kept && (to.Nullable || !kept.Equals("NULL", StringComparison.OrdinalIgnoreCase)))
        {
            var (from, target) = (Family(change.From.StoreType), Family(type));
            if (from == target && target != "") to = to with { DefaultSql = kept };
            else if (from == "char" && target == "text") to = to with { DefaultSql = kept.StartsWith('(') ? kept : $"({kept})" };   // TEXT takes only expressions
        }
        if (to.CharacterSet is not null || to.Collation is not null) return to;
        var character = type.StartsWith("char", StringComparison.OrdinalIgnoreCase) || type.StartsWith("varchar", StringComparison.OrdinalIgnoreCase)
            || type.Contains("text", StringComparison.OrdinalIgnoreCase) || type.StartsWith("enum(", StringComparison.OrdinalIgnoreCase)
            || type.StartsWith("set(", StringComparison.OrdinalIgnoreCase);
        return character ? to with { CharacterSet = change.From.CharacterSet, Collation = change.From.Collation } : to;
    }

    /// <summary>Between types of one family the replacement value fits both, and the table is copied only once.</summary>
    protected override bool BackfillsAfterTypeChange(AlterColumnChange change)
    {
        var (from, to) = (Family(change.From.StoreType), Family(change.To.StoreType));
        return from != to && !(from == "char" && to == "text");
    }

    // Types whose defaults can be carried over to one another as they are; any other type only to itself.
    private static string Family(string storeType)
    {
        var name = storeType.Split('(', ' ')[0].ToLowerInvariant();
        return name switch
        {
            "char" or "varchar" => "char",
            "tinytext" or "text" or "mediumtext" or "longtext" => "text",
            "tinyint" or "smallint" or "mediumint" or "int" or "bigint" => "int",
            "enum" or "set" => storeType,   // the member may be gone
            _ => name,
        };
    }

    /// <inheritdoc />
    protected override string DropIndex(DropIndexChange change) => $"DROP INDEX {Q(change.Name)} ON {Table(change.Table, change.Schema)}";

    /// <inheritdoc />
    protected override IReadOnlyList<string> DropForeignKey(DropForeignKeyChange change) =>
        [$"ALTER TABLE {Table(change.Table, change.Schema)} DROP FOREIGN KEY {Q(change.Name)}"];
}

/// <summary>DDL option values are names, not arbitrary SQL fragments.</summary>
internal static class MySqlDdlToken
{
    public static bool IsValid(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        foreach (var c in value)
            if (!char.IsAsciiLetterOrDigit(c) && c != '_') return false;
        return true;
    }

    public static string Checked(string value) => IsValid(value)
        ? value
        : throw new SqlRenderException("A MySQL DDL option name must contain only letters, digits and underscores.");
}

/// <summary>Table options of MySQL tables: <c>[MySqlTable]</c> hints over the connection's defaults.</summary>
internal static class MySqlTableOptions
{
    public static IReadOnlyDictionary<string, string> For(EntityMap map, DataConnectionConfig config)
    {
        var options = config.MySql ?? new MySqlOptions();
        var hint = map.Hint<MySqlTableAttribute>();
        var result = new Dictionary<string, string>
        {
            ["engine"] = hint?.Engine ?? options.DefaultEngine,
            ["charset"] = hint?.Charset ?? options.CharacterSet,
            ["collation"] = hint?.Collation ?? options.Collation,
        };
        if (hint?.RowFormat is { } rowFormat) result["row_format"] = rowFormat;
        return result;
    }
}
