using CL.Data.Sql;

namespace CL.Data.Sqlite;

/// <summary>
/// SQLite dialect:
/// <list type="bullet">
/// <item>ANSI quoting.</item>
/// <item><c>strftime</c> date parts over the UTC ISO-8601 text CL.Data stores.</item>
/// <item>Floor and ceiling built from casts (math functions are not always compiled in).</item>
/// <item>Multi-argument <c>MIN</c>/<c>MAX</c>, and <c>json_extract</c>/<c>json_type</c>.</item>
/// <item>No row locks: transactions take the write lock instead.</item>
/// </list>
/// </summary>
public sealed class SqliteSqlDialect : SqlDialect
{
    /// <inheritdoc />
    public override int PackedListThreshold => 16383;   // half the 32766 parameters a statement can carry

    /// <inheritdoc />
    public override (string Open, string Close)? PackedList(PackedListKind kind, bool negated) =>
        kind == PackedListKind.Guid ? null : ((negated ? " NOT IN" : " IN") + " (SELECT value FROM json_each(", "))");

    /// <inheritdoc />
    public override bool RewritesModulo(bool floating) => true;

    /// <inheritdoc />
    public override void RenderPaging(SqlWriter w, SelectStatement select)
    {
        w.Append(" LIMIT ");
        if (select.Limit is not null) w.Expr(select.Limit);
        else w.Append("-1");
        if (select.Offset is not null) w.Append(" OFFSET ").Expr(select.Offset);
    }

    /// <inheritdoc />
    public override bool IntervalsNeedOrdering => true;   // stored as text: '1.00:00:00' sorts before '12:00:00'

    /// <inheritdoc />
    public override void RenderLock(SqlWriter w, LockClause clause) { }   // BEGIN IMMEDIATE transactions serialize writers

    /// <inheritdoc />
    public override bool IntegralDecimalsAreIntegers => true;   // NUMERIC affinity stores 7.00 as the integer 7

    /// <inheritdoc />
    public override void RenderFunction(SqlWriter w, FunctionExpr function)
    {
        var a = function.Arguments;
        switch (function.Function)
        {
            case SqlFunction.Length: Call(w, "LENGTH", a); break;
            case SqlFunction.IndexOf: w.Append("(INSTR(").Expr(a[0]).Append(", ").Expr(a[1]).Append(") - 1)"); break;
            case SqlFunction.Substring: Call(w, "SUBSTR", a); break;
            case SqlFunction.Least: Call(w, "MIN", a); break;
            case SqlFunction.Greatest: Call(w, "MAX", a); break;
            case SqlFunction.Floor:
                w.Append("(CAST(").Expr(a[0]).Append(" AS INTEGER) - (").Expr(a[0]).Append(" < CAST(").Expr(a[0]).Append(" AS INTEGER)))");
                break;
            case SqlFunction.Ceiling:
                w.Append("(CAST(").Expr(a[0]).Append(" AS INTEGER) + (").Expr(a[0]).Append(" > CAST(").Expr(a[0]).Append(" AS INTEGER)))");
                break;
            case SqlFunction.Year: Part(w, "%Y", a[0]); break;
            case SqlFunction.Month: Part(w, "%m", a[0]); break;
            case SqlFunction.Day: Part(w, "%d", a[0]); break;
            case SqlFunction.Hour: Part(w, "%H", a[0]); break;
            case SqlFunction.Minute: Part(w, "%M", a[0]); break;
            case SqlFunction.Second: Part(w, "%S", a[0]); break;
            case SqlFunction.DayOfWeek: Part(w, "%w", a[0]); break;
            // Date/time values are text, so a result must look like the bound value it is compared with: a DateTime is
            // 'yyyy-MM-dd HH:mm:ss', a DateTimeOffset has '+00:00' after it (UtcOffset).
            case SqlFunction.Date: w.Append("strftime('%Y-%m-%d 00:00:00', ").Expr(a[0]).Append(')'); break;
            case SqlFunction.BucketUtc:
                w.Append("datetime(unixepoch(").Expr(a[0]).Append(") - ((unixepoch(").Expr(a[0]).Append(") % ").Operand(a[1])
                 .Append(" + ").Operand(a[1]).Append(") % ").Operand(a[1]).Append("), 'unixepoch')");
                break;
            case SqlFunction.IntervalOrder: w.Append('(').Expr(a[0]).Append(" COLLATE ").Append(SqliteFunctions.DurationCollation).Append(')'); break;
            case SqlFunction.UtcOffset: w.Append('(').Expr(a[0]).Append(" || '+00:00')"); break;
            // A decimal has no storage class of its own: REAL makes the division fractional.
            case SqlFunction.CastDouble or SqlFunction.CastDecimal: w.Append("CAST(").Expr(a[0]).Append(" AS REAL)"); break;
            case SqlFunction.UtcNow: w.Append("strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')"); break;
            case SqlFunction.JsonValue: Call(w, "json_extract", a); break;
            case SqlFunction.JsonExists: w.Append("(json_type(").Expr(a[0]).Append(", ").Expr(a[1]).Append(") IS NOT NULL)"); break;
            case SqlFunction.JsonContains:
                Call(w, "cl_json_contains", a);
                break;
            case SqlFunction.FullTextMatch:
                w.Append('(').Expr(a[0]).Append(" MATCH ").Expr(a[1]).Append(')');
                break;
            default: base.RenderFunction(w, function); break;
        }
    }

    private static void Part(SqlWriter w, string format, SqlExpr value) =>
        w.Append("CAST(strftime('").Append(format).Append("', ").Expr(value).Append(") AS INTEGER)");

    /// <inheritdoc />
    public override string RenderTruncate(string quotedTable) => "DELETE FROM " + quotedTable;   // SQLite has no TRUNCATE
}
