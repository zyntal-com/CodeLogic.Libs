using CL.Data.Sql;

namespace CL.Data.MySql;

/// <summary>
/// MySQL 8 dialect: backtick identifiers, <c>CONCAT</c> (<c>||</c> means OR in MySQL), upserts that insert first
/// (so they lock no gap) and then update the row with the planned key, native <c>DELETE ... LIMIT</c>, and <c>!</c> as the
/// LIKE escape so <c>NO_BACKSLASH_ESCAPES</c> cannot change its meaning.
/// </summary>
public sealed class MySqlSqlDialect : SqlDialect
{
    /// <inheritdoc />
    public override int PackedListThreshold => 32767;   // half the 65535 parameters a statement can carry

    /// <inheritdoc />
    public override (string Open, string Close)? PackedList(PackedListKind kind, bool negated) =>
        kind != PackedListKind.Integer ? null   // a string from JSON_TABLE has a length and a collation of its own
            : ((negated ? " NOT IN" : " IN") + " (SELECT v FROM JSON_TABLE(", ", '$[*]' COLUMNS (v BIGINT PATH '$')) AS cl_list)");

    /// <summary>
    /// A FLOAT column compared with a plain 0.1 is compared as DOUBLE and is not equal to it, and a JSON column is never
    /// equal to a text: both values are cast to the column's type.
    /// </summary>
    public override void RenderComparedParameter(SqlWriter w, ParameterExpr parameter)
    {
        var column = parameter.Value.Column;
        var type = column is null || column.NativeType is not null || column.Hint<MySqlColumnAttribute>()?.Type is not null ? null
            : column.DataType switch
            {
                DataType.Real when parameter.Value.BoxedValue is float => "FLOAT",
                DataType.Json when parameter.Value.BoxedValue is string => "JSON",
                _ => null,
            };
        if (type is null) base.RenderComparedParameter(w, parameter);
        else w.Append("CAST(").Expr(parameter).Append(" AS ").Append(type).Append(')');
    }

    /// <inheritdoc />
    public override SqlLexicon Lexicon => SqlLexicon.MySql;

    private const string ExcludedAlias = "excluded";

    /// <inheritdoc />
    protected override char OpenQuote => '`';

    /// <inheritdoc />
    protected override char CloseQuote => '`';

    /// <inheritdoc />
    public override char LikeEscape => '!';

    /// <inheritdoc />
    public override void RenderPaging(SqlWriter w, SelectStatement select)
    {
        // MySQL has no OFFSET without LIMIT; the documented idiom is the largest unsigned BIGINT.
        w.Append(" LIMIT ");
        if (select.Limit is not null) w.Expr(select.Limit);
        else w.Append("18446744073709551615");
        if (select.Offset is not null) w.Append(" OFFSET ").Expr(select.Offset);
    }

    /// <inheritdoc />
    public override void RenderConcat(SqlWriter w, SqlExpr left, SqlExpr right) =>
        w.Append("CONCAT(").Expr(left).Append(", ").Expr(right).Append(')');

    /// <inheritdoc />
    public override string IntegerDivideOperator => " DIV ";   // "/" is decimal division in MySQL, also between integers

    /// <inheritdoc />
    public override void RenderFunction(SqlWriter w, FunctionExpr function)
    {
        var a = function.Arguments;
        switch (function.Function)
        {
            // CAST rounds; .NET casts discard the fraction.
            case SqlFunction.CastInteger or SqlFunction.CastBigInteger: w.Append("CAST(TRUNCATE(").Expr(a[0]).Append(", 0) AS SIGNED)"); break;
            case SqlFunction.CastDouble: w.Append("CAST(").Expr(a[0]).Append(" AS DOUBLE)"); break;
            // ROUND of a DOUBLE follows the C library (midpoints to even on most platforms); of a DECIMAL it is exact.
            case SqlFunction.RoundDouble: w.Append("ROUND(CAST(").Expr(a[0]).Append(" AS DECIMAL(65, 30)), ").Expr(a[1]).Append(')'); break;
            case SqlFunction.Year: Call(w, "YEAR", a); break;
            case SqlFunction.Month: Call(w, "MONTH", a); break;
            case SqlFunction.Day: Call(w, "DAY", a); break;
            case SqlFunction.Hour: Call(w, "HOUR", a); break;
            case SqlFunction.Minute: Call(w, "MINUTE", a); break;
            case SqlFunction.Second: Call(w, "SECOND", a); break;
            case SqlFunction.DayOfWeek: w.Append("(DAYOFWEEK(").Expr(a[0]).Append(") - 1)"); break;
            case SqlFunction.Date: Call(w, "DATE", a); break;
            case SqlFunction.BucketUtc:
                // Plain date arithmetic: UNIX_TIMESTAMP and FROM_UNIXTIME would read the stored UTC value in the session time zone.
                w.Append("TIMESTAMPADD(SECOND, FLOOR(TIMESTAMPDIFF(SECOND, '1970-01-01', ").Expr(a[0]).Append(") / ").Operand(a[1])
                 .Append(") * ").Operand(a[1]).Append(", CAST('1970-01-01' AS DATETIME))");
                break;
            case SqlFunction.UtcNow: w.Append("UTC_TIMESTAMP(6)"); break;
            case SqlFunction.JsonValue: w.Append("JSON_UNQUOTE(JSON_EXTRACT(").Expr(a[0]).Append(", ").Expr(a[1]).Append("))"); break;
            case SqlFunction.JsonExists: w.Append("JSON_CONTAINS_PATH(").Expr(a[0]).Append(", 'one', ").Expr(a[1]).Append(')'); break;
            case SqlFunction.JsonContains: Call(w, "JSON_CONTAINS", a); break;
            case SqlFunction.FullTextMatch:
                w.Append("MATCH(").Expr(a[0]).Append(") AGAINST (").Expr(a[1]).Append(" IN NATURAL LANGUAGE MODE)");
                break;
            default: base.RenderFunction(w, function); break;
        }
    }

    /// <inheritdoc />
    public override void RenderInsert(SqlWriter w, InsertStatement insert)
    {
        if (insert.Columns.Count != 0)
        {
            base.RenderInsert(w, insert);
            return;
        }
        // MySQL uses an empty column list and one empty value tuple per row instead of DEFAULT VALUES.
        w.Append("INSERT INTO ").Table(insert.Table, withAlias: false).Append(" ()");
        RenderInsertValues(w, insert);
        if (insert.Returning.Count > 0) RenderReturning(w, insert.Returning);
    }

    /// <inheritdoc />
    public override void RenderReturning(SqlWriter w, IReadOnlyList<string> columns) =>
        throw new SqlRenderException("MySQL has no RETURNING; generated keys come from LAST_INSERT_ID().");

    /// <inheritdoc />
    public override void RenderDelete(SqlWriter w, DeleteStatement delete)
    {
        // MySQL rejects a subquery on the table being deleted from, but supports DELETE ... LIMIT directly.
        w.Append("DELETE FROM ").Table(delete.Table, withAlias: false);
        if (delete.Where is not null) w.Append(" WHERE ").Predicate(delete.Where);
        if (delete.Limit is null) return;
        if (delete.OrderBy.Count > 0)
        {
            w.Append(" ORDER BY ");
            w.List(delete.OrderBy, static (writer, o) => writer.Expr(o.Expression).Append(o.Descending ? " DESC" : ""));
        }
        w.Append(" LIMIT ").Expr(delete.Limit);
    }

    /// <inheritdoc />
    public override void RenderExcluded(SqlWriter w, string column) => w.Identifier(ExcludedAlias).Append('.').Identifier(column);

    /// <inheritdoc />
    public override bool UpsertRequiresTransaction => true;

    /// <inheritdoc />
    public override int UpsertParameterMultiplier => 3;   // the insert, the update and the check each bind the row

    /// <inheritdoc />
    public override bool UpsertRequiresMappedConflictKey => true;

    /// <summary>
    /// Writes each row as an insert that tolerates a duplicate, then an update of the row with the planned key, then a check.
    /// The insert comes first because a search for a key that is not there (<c>UPDATE</c>, <c>SELECT ... FOR UPDATE</c>)
    /// locks the gap it would go into: two transactions adding different keys to the same gap then hold it together and
    /// deadlock when they insert. An insert locks no gap.
    /// </summary>
    public override void RenderUpsert(SqlWriter w, UpsertStatement upsert)
    {
        var insert = upsert.Insert;
        // Match only the planned key. A collision on another unique index fails a plain INSERT.
        // Process rows in input order so repeated keys still apply each update or increment.
        const string targetAlias = "cl_target";
        var target = insert.Table with { Alias = targetAlias };
        var updates = !upsert.IgnoreOnConflict && upsert.UpdateSet.Count > 0;
        foreach (var row in insert.Rows)
        {
            if (HasNullKey(insert.Columns, row, upsert.ConflictColumns))
            {
                // A key with a NULL part matches no row, so this row can only be inserted.
                InsertInto(w, target, insert.Columns);
                Values(w, row);
                w.Append(";\n");
                continue;
            }

            if (upsert.CheckBeforeInsert)
            {
                // An attempted insert uses up an identity value also when it ends as a duplicate, so look for the row first.
                if (updates) UpdateByKey(w, target, targetAlias, upsert, row, onlyAfterDuplicate: false);
                InsertIfMissing(w, target, targetAlias, upsert, row, onlyAfterDuplicate: false);
                continue;
            }

            // A no-op assignment turns a duplicate on any unique index into "no rows affected" (INSERT IGNORE would also
            // hide truncation and other errors). Affected rows count changes only, so ROW_COUNT() is 1 after an insert.
            InsertInto(w, target, insert.Columns);
            Values(w, row);
            var key = upsert.ConflictColumns[0];
            w.Append(" ON DUPLICATE KEY UPDATE ").Identifier(key).Append(" = ").Identifier(key).Append(";\n");
            if (updates) UpdateByKey(w, target, targetAlias, upsert, row, onlyAfterDuplicate: true);
            // The duplicate was on another unique index when no row has the planned key: this insert reports it.
            // After the update ROW_COUNT() no longer tells whether the first insert wrote the row.
            InsertIfMissing(w, target, targetAlias, upsert, row, onlyAfterDuplicate: !updates);
        }
    }

    private static bool HasNullKey(IReadOnlyList<string> columns, IReadOnlyList<SqlExpr> row, IReadOnlyList<string> keys)
    {
        for (var i = 0; i < columns.Count; i++)
            if (row[i] is NullExpr && keys.Contains(columns[i])) return true;
        return false;
    }

    private static void InsertInto(SqlWriter w, TableRef target, IReadOnlyList<string> columns) =>
        w.Append("INSERT INTO ").Table(target, withAlias: false).Append(" (").Identifiers(columns).Append(')');

    private static void Values(SqlWriter w, IReadOnlyList<SqlExpr> row)
    {
        w.Append(" VALUES (");
        w.List(row, static (writer, e) => writer.Expr(e));
        w.Append(')');
    }

    private void UpdateByKey(SqlWriter w, TableRef target, string targetAlias, UpsertStatement upsert, IReadOnlyList<SqlExpr> row,
        bool onlyAfterDuplicate)
    {
        w.Append("UPDATE ").Table(target).Append(" INNER JOIN ");
        Source(w, upsert.Insert.Columns, row);
        w.Append(" ON ");
        KeyMatch(w, targetAlias, upsert.ConflictColumns);
        if (upsert.GuardColumn is { } guard)
        {
            w.Append(" AND ");
            KeyMatch(w, targetAlias, [guard]);
        }
        w.Append(" SET ");
        w.List(upsert.UpdateSet, (writer, s) => writer.Identifier(targetAlias).Append('.').Identifier(s.Column)
            .Append(" = ").Expr(QualifyColumns(s.Value, targetAlias)));
        if (onlyAfterDuplicate) w.Append(" WHERE ROW_COUNT() = 0");   // the insert before it wrote nothing
        w.Append(";\n");
    }

    private static void InsertIfMissing(SqlWriter w, TableRef target, string targetAlias, UpsertStatement upsert, IReadOnlyList<SqlExpr> row,
        bool onlyAfterDuplicate)
    {
        var columns = upsert.Insert.Columns;
        InsertInto(w, target, columns);
        w.Append(" SELECT ");
        w.List(columns, static (writer, c) => writer.Identifier(ExcludedAlias).Append('.').Identifier(c));
        w.Append(" FROM ");
        Source(w, columns, row);
        w.Append(" WHERE ");
        if (onlyAfterDuplicate) w.Append("ROW_COUNT() = 0 AND ");
        w.Append("NOT EXISTS (SELECT 1 FROM ").Table(target).Append(" WHERE ");
        KeyMatch(w, targetAlias, upsert.ConflictColumns);
        w.Append(" FOR UPDATE);\n");
    }

    private static void Source(SqlWriter w, IReadOnlyList<string> columns, IReadOnlyList<SqlExpr> row)
    {
        w.Append("(SELECT ");
        for (var i = 0; i < columns.Count; i++)
        {
            if (i > 0) w.Append(", ");
            w.Expr(row[i]).Append(" AS ").Identifier(columns[i]);
        }
        w.Append(") AS ").Identifier(ExcludedAlias);
    }

    private static void KeyMatch(SqlWriter w, string target, IReadOnlyList<string> keys)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            if (i > 0) w.Append(" AND ");
            var key = keys[i];
            w.Identifier(target).Append('.').Identifier(key).Append(" = ").Identifier(ExcludedAlias).Append('.').Identifier(key);
        }
    }

    /// <inheritdoc />
    public override string RenderBatchedDelete(string quotedTable, string predicate, int batchSize, IReadOnlyList<string> quotedKeyColumns) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"DELETE FROM {quotedTable} WHERE {predicate} LIMIT {batchSize}");
}
