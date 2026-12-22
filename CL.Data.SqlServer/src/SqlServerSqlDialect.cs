using CL.Data.Sql;

namespace CL.Data.SqlServer;

/// <summary>
/// SQL Server dialect (2019 and later):
/// <list type="bullet">
/// <item><c>[bracket]</c> identifiers.</item>
/// <item><c>1</c>/<c>0</c> booleans, with conditions turned into <c>CASE</c> in value positions.</item>
/// <item><c>TOP</c>, or <c>OFFSET ... FETCH</c> with an <c>ORDER BY</c>.</item>
/// <item>Locking table hints.</item>
/// <item><c>OUTPUT INSERTED</c>.</item>
/// <item><c>DELETE TOP</c>.</item>
/// <item>A serializable two-statement upsert.</item>
/// </list>
/// </summary>
public sealed class SqlServerSqlDialect : SqlDialect
{
    /// <inheritdoc />
    public override int PackedListThreshold => 1000;   // a statement carries 2100 parameters at most

    /// <inheritdoc />
    public override (string Open, string Close)? PackedList(PackedListKind kind, bool negated)
    {
        var type = kind switch { PackedListKind.Integer => "bigint", PackedListKind.Guid => "uniqueidentifier", _ => "nvarchar(max)" };
        return ((negated ? " NOT IN" : " IN") + " (SELECT v FROM OPENJSON(", $") WITH (v {type} '$'))");
    }

    /// <summary>
    /// A <c>datetime</c> column holds steps of 1/300 second. Compared with a <c>datetime2</c> its .003 and .007 are not equal to
    /// what was read from it: the value is cast to the column's type.
    /// </summary>
    public override void RenderComparedParameter(SqlWriter w, ParameterExpr parameter)
    {
        var type = parameter.Value.Column is { } column ? column.Hint<SqlServerColumnAttribute>()?.Type ?? column.NativeType : null;
        if (type is not null && type.Trim().Equals("datetime", StringComparison.OrdinalIgnoreCase)) w.Append("CAST(").Expr(parameter).Append(" AS datetime)");
        else base.RenderComparedParameter(w, parameter);
    }

    /// <inheritdoc />
    public override bool RewritesModulo(bool floating) => floating;

    /// <inheritdoc />
    protected override string LongCountPrefix => "COUNT_BIG(";

    /// <inheritdoc />
    public override bool CanReadBack => true;

    private const string ExcludedAlias = "excluded";

    /// <inheritdoc />
    protected override char OpenQuote => '[';

    /// <inheritdoc />
    protected override char CloseQuote => ']';

    /// <inheritdoc />
    protected override bool EscapesBracketInLike => true;

    /// <inheritdoc />
    public override bool UpsertRequiresTransaction => true;

    /// <inheritdoc />
    public override bool UpsertRejectsDuplicateKeys => true;   // the second INSERT ... SELECT inserts both rows

    /// <inheritdoc />
    public override int UpsertParameterMultiplier => 2;

    /// <inheritdoc />
    public override void RenderLiteral(SqlWriter w, object value) =>
        w.Append(value is bool b ? (b ? "1" : "0") : SqlWriter.FormatNumber(value));

    /// <inheritdoc />
    public override void RenderConditionLiteral(SqlWriter w, bool value) => w.Append(value ? "1 = 1" : "1 = 0");

    /// <inheritdoc />
    public override void RenderProjection(SqlWriter w, SqlExpr expression)
    {
        if (SqlPredicates.IsPredicate(expression) && expression is not LiteralExpr)
            w.Append("CASE WHEN ").Condition(expression).Append(" THEN 1 ELSE 0 END");
        else
            w.Expr(expression);
    }

    /// <inheritdoc />
    public override void RenderSelectPrefix(SqlWriter w, SelectStatement select)
    {
        if (select.Limit is not null && select.Offset is null) w.Append("TOP (").Expr(select.Limit).Append(") ");
    }

    /// <inheritdoc />
    public override void RenderPaging(SqlWriter w, SelectStatement select)
    {
        if (select.Offset is null) return;   // a plain limit is TOP (n)
        if (select.OrderBy.Count == 0) w.Append(" ORDER BY (SELECT NULL)");
        w.Append(" OFFSET ").Expr(select.Offset).Append(" ROWS");
        if (select.Limit is not null) w.Append(" FETCH NEXT ").Expr(select.Limit).Append(" ROWS ONLY");
    }

    /// <inheritdoc />
    public override void RenderTableHints(SqlWriter w, SelectStatement select)
    {
        if (select.Lock is not { } clause) return;
        w.Append(clause.Mode == LockMode.Update ? " WITH (UPDLOCK, ROWLOCK" : " WITH (HOLDLOCK, ROWLOCK");
        w.Append(clause.Wait switch
        {
            LockWait.NoWait => ", NOWAIT)",
            LockWait.SkipLocked => ", READPAST)",
            _ => ")",
        });
    }

    /// <inheritdoc />
    public override void RenderLock(SqlWriter w, LockClause clause) { }   // expressed as table hints

    /// <inheritdoc />
    public override void RenderConcat(SqlWriter w, SqlExpr left, SqlExpr right) =>
        w.Append("CONCAT(").Expr(left).Append(", ").Expr(right).Append(')');

    /// <inheritdoc />
    public override void RenderFunction(SqlWriter w, FunctionExpr function)
    {
        var a = function.Arguments;
        switch (function.Function)
        {
            // LEN ignores trailing spaces; .NET Length counts UTF-16 code units, which is what nvarchar stores.
            case SqlFunction.IndexOf: w.Append("(CHARINDEX(").Expr(a[1]).Append(", ").Expr(a[0]).Append(") - 1)"); break;
            case SqlFunction.Length: w.Append("CAST(DATALENGTH(CAST(").Expr(a[0]).Append(" AS nvarchar(max))) / 2 AS int)"); break;
            case SqlFunction.CastDouble: w.Append("CAST(").Expr(a[0]).Append(" AS float)"); break;
            case SqlFunction.Year: Call(w, "YEAR", a); break;
            case SqlFunction.Month: Call(w, "MONTH", a); break;
            case SqlFunction.Day: Call(w, "DAY", a); break;
            case SqlFunction.Hour: DatePart(w, "hour", a[0]); break;
            case SqlFunction.Minute: DatePart(w, "minute", a[0]); break;
            case SqlFunction.Second: DatePart(w, "second", a[0]); break;
            case SqlFunction.DayOfWeek:
                // 0 = Sunday whatever SET DATEFIRST says.
                w.Append("((DATEPART(weekday, ").Expr(a[0]).Append(") + @@DATEFIRST - 1) % 7)");
                break;
            case SqlFunction.Date: w.Append("CAST(").Expr(a[0]).Append(" AS date)"); break;
            case SqlFunction.BucketUtc:
            {
                // DATEADD takes an int, and seconds since 1970 pass int.MaxValue in January 2038 (error 8115). Add whole days,
                // then the remaining seconds of the day, both well inside int for any datetime2.
                void Seconds() => w.Append("DATEDIFF_BIG(second, '1970-01-01', ").Expr(a[0]).Append(')');
                void Bucketed()
                {
                    w.Append('(');
                    Seconds();
                    w.Append(" - ((");
                    Seconds();
                    w.Append(" % ").Operand(a[1]).Append(" + ").Operand(a[1]).Append(") % ").Operand(a[1]).Append("))");
                }
                w.Append("DATEADD(second, CAST(");
                Bucketed();
                w.Append(" % 86400 AS int), DATEADD(day, CAST(");
                Bucketed();
                w.Append(" / 86400 AS int), CAST('1970-01-01' AS datetime2)))");
                break;
            }
            case SqlFunction.UtcNow: w.Append("SYSUTCDATETIME()"); break;
            case SqlFunction.Least: MinMax(w, a, "<="); break;       // LEAST/GREATEST need SQL Server 2022
            case SqlFunction.Greatest: MinMax(w, a, ">="); break;
            case SqlFunction.JsonValue: Call(w, "JSON_VALUE", a); break;
            case SqlFunction.JsonExists:
                w.Append("(JSON_QUERY(").Expr(a[0]).Append(", ").Expr(a[1]).Append(") IS NOT NULL OR JSON_VALUE(")
                 .Expr(a[0]).Append(", ").Expr(a[1]).Append(") IS NOT NULL)");
                break;
            case SqlFunction.JsonContains:
                throw new SqlRenderException("SQL Server has no JSON containment test; use SqlFn.Json.Value or Exists.");
            case SqlFunction.FullTextMatch: Call(w, "CONTAINS", a); break;
            default: base.RenderFunction(w, function); break;
        }
    }

    private static void DatePart(SqlWriter w, string part, SqlExpr value) =>
        w.Append("DATEPART(").Append(part).Append(", ").Expr(value).Append(')');

    private static void MinMax(SqlWriter w, IReadOnlyList<SqlExpr> args, string op)
    {
        if (args.Count == 1)
        {
            w.Expr(args[0]);
            return;
        }
        // One flat CASE: a value wins when it beats every later one (an earlier one that lost was beaten by one of them).
        // NULLs are skipped, as LEAST/GREATEST do on SQL Server 2022. Nesting the pairs would double the SQL per argument.
        var comparison = op == "<=" ? SqlBinaryOperator.LessThanOrEqual : SqlBinaryOperator.GreaterThanOrEqual;
        var whens = new CaseWhen[args.Count - 1];
        for (var i = 0; i < whens.Length; i++)
        {
            SqlExpr? wins = null;
            for (var j = i + 1; j < args.Count; j++)
            {
                var beats = new BinaryExpr(SqlBinaryOperator.Or, new BinaryExpr(comparison, args[i], args[j]), new IsNullExpr(args[j]));
                wins = wins is null ? beats : new BinaryExpr(SqlBinaryOperator.And, wins, beats);
            }
            whens[i] = new CaseWhen(wins!, args[i]);
        }
        w.Expr(new CaseExpr(whens, args[^1]));
    }

    /// <inheritdoc />
    public override void RenderInsert(SqlWriter w, InsertStatement insert)
    {
        var target = insert.Table with { Alias = null };
        IdentityInsert(w, insert, target, () =>
        {
            w.Append("INSERT INTO ").Table(target);
            if (insert.Columns.Count == 0)
            {
                if (insert.Rows.Count != 1)
                    throw new SqlRenderException("SQL Server requires one DEFAULT VALUES insert per row.");
                if (!insert.ReadBack) Output(w, insert.Returning);
                w.Append(" DEFAULT VALUES");
                return;
            }
            w.Append(" (").Identifiers(insert.Columns).Append(')');
            if (!insert.ReadBack) Output(w, insert.Returning);
            RenderInsertValues(w, insert);
        });
        if (insert.ReadBack) ReadBack(w, target, insert.Returning, insert.ReadBackWhere, updated: false);
    }

    /// <summary>
    /// Writes <paramref name="body"/> (an INSERT); when the rows carry identity values, between <c>SET IDENTITY_INSERT ON/OFF</c>.
    /// The setting is per session, so a failing insert switches it off again before rethrowing; otherwise the pooled
    /// connection would keep it on and the next explicit insert into another table would fail.
    /// </summary>
    private static void IdentityInsert(SqlWriter w, InsertStatement insert, TableRef target, Action body)
    {
        if (!insert.ExplicitIdentity)
        {
            body();
            return;
        }
        w.Append("SET IDENTITY_INSERT ").Table(target).Append(" ON;\nBEGIN TRY\n");
        body();
        w.Append(";\nEND TRY\nBEGIN CATCH\nSET IDENTITY_INSERT ").Table(target).Append(" OFF;\nTHROW;\nEND CATCH;\nSET IDENTITY_INSERT ").Table(target).Append(" OFF;");
    }

    /// <inheritdoc />
    public override void RenderUpdate(SqlWriter w, UpdateStatement update)
    {
        w.Append("UPDATE ").Table(update.Table, withAlias: false).Append(" SET ");
        w.List(update.Set, static (writer, s) => writer.Identifier(s.Column).Append(" = ").Value(s.Value));
        if (update.ReadBackWhere is null) Output(w, update.Returning);
        if (update.Where is not null) w.Append(" WHERE ").Predicate(update.Where);
        if (update.ReadBackWhere is { } row) ReadBack(w, update.Table, update.Returning, row, updated: true);
    }

    /// <summary>
    /// The returned columns by a query after the statement: OUTPUT without INTO fails on a table with triggers (error 334).
    /// An update that matched no row returns none (<c>@@ROWCOUNT</c>), as OUTPUT would. <c>SCOPE_IDENTITY()</c> is not
    /// affected by what a trigger inserts.
    /// </summary>
    private static void ReadBack(SqlWriter w, TableRef table, IReadOnlyList<string> columns, SqlExpr? row, bool updated)
    {
        w.Append(";\nSELECT ").Identifiers(columns).Append(" FROM ").Table(table, withAlias: false).Append(" WHERE ");
        if (row is null) w.Append("$IDENTITY = SCOPE_IDENTITY()");
        else w.Predicate(row);
        if (updated) w.Append(" AND @@ROWCOUNT > 0");
    }

    /// <inheritdoc />
    public override void RenderReturning(SqlWriter w, IReadOnlyList<string> columns) => Output(w, columns);

    private static void Output(SqlWriter w, IReadOnlyList<string> columns)
    {
        if (columns.Count == 0) return;
        w.Append(" OUTPUT ");
        w.List(columns, static (writer, c) => writer.Append("INSERTED.").Identifier(c));
    }

    /// <inheritdoc />
    public override void RenderDelete(SqlWriter w, DeleteStatement delete)
    {
        // DELETE TOP (n) takes arbitrary rows; an ordered batch goes through the key subquery (SELECT TOP (n) ... ORDER BY).
        if (delete.Limit is not null && delete.OrderBy.Count > 0)
        {
            if (delete.KeyColumns.Count > 1)
            {
                // SQL Server has no row-value IN predicate. An updatable CTE selects exactly the rows
                // requested in the ordered TOP and avoids a second lookup by their composite key.
                var cte = string.Equals(delete.Table.Name, "cl_delete", StringComparison.OrdinalIgnoreCase)
                    ? "cl_delete_rows" : "cl_delete";
                w.Append(";WITH ").Identifier(cte).Append(" AS (");
                w.Select(new SelectStatement(delete.Table with { Alias = null })
                {
                    Where = delete.Where,
                    OrderBy = delete.OrderBy,
                    Limit = delete.Limit,
                });
                w.Append(") DELETE FROM ").Identifier(cte);
                return;
            }
            base.RenderDelete(w, delete);
            return;
        }
        w.Append("DELETE ");
        if (delete.Limit is not null) w.Append("TOP (").Expr(delete.Limit).Append(") ");
        w.Append("FROM ").Table(delete.Table, withAlias: false);
        if (delete.Where is not null) w.Append(" WHERE ").Predicate(delete.Where);
    }

    /// <inheritdoc />
    public override void RenderExcluded(SqlWriter w, string column) => w.Identifier(ExcludedAlias).Append('.').Identifier(column);

    /// <summary>
    /// Writes an UPDATE of the existing rows from a <c>VALUES</c> source, then an INSERT of the missing ones. Both take
    /// update/range locks (<c>UPDLOCK, SERIALIZABLE</c>), and the executor runs them in one transaction, so concurrent
    /// upserts of the same key cannot both insert.
    /// </summary>
    public override void RenderUpsert(SqlWriter w, UpsertStatement upsert)
    {
        var insert = upsert.Insert;
        var target = insert.Table with { Alias = null };
        // The incoming rows are called 'excluded'; a table of that name gets an alias.
        var existing = target.Name.Equals(ExcludedAlias, StringComparison.OrdinalIgnoreCase) ? target with { Alias = "upsert_target" } : target;
        var name = existing.Alias ?? target.Name;

        if (!upsert.IgnoreOnConflict && upsert.UpdateSet.Count > 0)
        {
            w.Append("UPDATE ").Identifier(name).Append(" SET ");
            w.List(upsert.UpdateSet, (writer, s) => writer.Identifier(name).Append('.').Identifier(s.Column).Append(" = ")
                .Expr(QualifyColumns(s.Value, name)));
            w.Append(" FROM ").Table(existing).Append(" WITH (UPDLOCK, SERIALIZABLE) INNER JOIN ");
            Source(w, insert);
            w.Append(" ON ");
            KeyMatch(w, upsert.ConflictColumns, name);
            if (upsert.GuardColumn is { } guard)
                w.Append(" AND ").Identifier(name).Append('.').Identifier(guard).Append(" = ").Identifier(ExcludedAlias).Append('.').Identifier(guard);
            w.Append(";\n");
        }

        IdentityInsert(w, insert, target, () =>
        {
            w.Append("INSERT INTO ").Table(target).Append(" (").Identifiers(insert.Columns).Append(')');
            Output(w, insert.Returning);
            w.Append(" SELECT ");
            w.List(insert.Columns, static (writer, c) => writer.Identifier(ExcludedAlias).Append('.').Identifier(c));
            w.Append(" FROM ");
            Source(w, insert);
            w.Append(" WHERE NOT EXISTS (SELECT 1 FROM ").Table(existing).Append(" WITH (UPDLOCK, SERIALIZABLE) WHERE ");
            KeyMatch(w, upsert.ConflictColumns, name);
            w.Append(')');
        });
        w.Append(';');
    }

    private static void Source(SqlWriter w, InsertStatement insert)
    {
        w.Append('(');
        RenderInsertValues(w, insert);
        w.Append(") AS ").Identifier(ExcludedAlias).Append(" (").Identifiers(insert.Columns).Append(')');
    }

    private static void KeyMatch(SqlWriter w, IReadOnlyList<string> keys, string table)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            if (i > 0) w.Append(" AND ");
            w.Identifier(table).Append('.').Identifier(keys[i]).Append(" = ").Identifier(ExcludedAlias).Append('.').Identifier(keys[i]);
        }
    }

    /// <inheritdoc />
    public override string RenderBatchedDelete(string quotedTable, string predicate, int batchSize, IReadOnlyList<string> quotedKeyColumns) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"DELETE TOP ({batchSize}) FROM {quotedTable} WHERE {predicate}");
}
