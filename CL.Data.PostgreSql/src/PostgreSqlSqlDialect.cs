using CL.Data.Sql;

namespace CL.Data.PostgreSql;

/// <summary>
/// PostgreSQL dialect: ANSI quoting, <c>ON CONFLICT</c> upserts with <c>RETURNING</c>, integer date parts, UTC-correct
/// dates for <c>timestamptz</c>, <c>jsonb</c> path functions and full-text search with <c>websearch_to_tsquery</c>.
/// </summary>
public sealed class PostgreSqlSqlDialect : SqlDialect
{
    /// <inheritdoc />
    public override int PackedListThreshold => 32767;   // half the 65535 parameters a statement can carry

    /// <inheritdoc />
    public override (string Open, string Close)? PackedList(PackedListKind kind, bool negated) => negated ? (" <> ALL(", ")") : (" = ANY(", ")");

    /// <inheritdoc />
    public override SqlParameterValue PackList(PackedListKind kind, IReadOnlyList<object> values) => kind switch
    {
        PackedListKind.Integer => SqlParameterValue.Of(values.Select(v => (long)v).ToArray()),
        PackedListKind.Guid => SqlParameterValue.Of(values.Select(v => (Guid)v).ToArray()),
        _ => SqlParameterValue.Of(values.Select(v => (string)v).ToArray()),
    };

    /// <inheritdoc />
    public override bool RewritesModulo(bool floating) => floating;

    /// <inheritdoc />
    public override bool NullsFirstAscending => false;

    /// <inheritdoc />
    public override bool LocksComputedRows => false;   // FOR UPDATE is not allowed with DISTINCT, GROUP BY or aggregates

    /// <inheritdoc />
    public override bool UpsertRejectsDuplicateKeys => true;   // SQLSTATE 21000

    /// <inheritdoc />
    public override SqlLexicon Lexicon => SqlLexicon.PostgreSql;

    /// <inheritdoc />
    public override bool SupportsArrayFunctions => true;

    /// <inheritdoc />
    public override bool TryGetQueryFunction(System.Reflection.MethodInfo method, out SqlFunction function)
    {
        if (method.DeclaringType == typeof(PostgresRange))
        {
            if (method.Name == nameof(PostgresRange.Lower)) { function = SqlFunction.RangeLower; return true; }
            if (method.Name == nameof(PostgresRange.Upper)) { function = SqlFunction.RangeUpper; return true; }
        }
        return base.TryGetQueryFunction(method, out function);
    }

    /// <inheritdoc />
    public override bool SupportsRangeFunctions => true;

    /// <inheritdoc />
    public override void RenderFunction(SqlWriter w, FunctionExpr function)
    {
        var a = function.Arguments;
        switch (function.Function)
        {
            case SqlFunction.Year: Part(w, "YEAR", a[0]); break;
            case SqlFunction.Month: Part(w, "MONTH", a[0]); break;
            case SqlFunction.Day: Part(w, "DAY", a[0]); break;
            case SqlFunction.Hour: Part(w, "HOUR", a[0]); break;
            case SqlFunction.Minute: Part(w, "MINUTE", a[0]); break;
            case SqlFunction.Second: Part(w, "SECOND", a[0]); break;
            case SqlFunction.DayOfWeek: Part(w, "DOW", a[0]); break;
            // Midnight UTC as a timestamptz: a date would be compared with a bound time in the session time zone.
            case SqlFunction.Date: w.Append("to_timestamp(floor(extract(epoch FROM ").Expr(a[0]).Append(") / 86400) * 86400)"); break;
            case SqlFunction.BucketUtc:
                w.Append("to_timestamp(floor(extract(epoch FROM ").Expr(a[0]).Append(") / ").Operand(a[1]).Append(") * ").Operand(a[1]).Append(')');
                break;
            // There is no round(double precision, integer), and round(double precision) rounds midpoints to even.
            case SqlFunction.RoundDouble: w.Append("ROUND(CAST(").Expr(a[0]).Append(" AS numeric), ").Expr(a[1]).Append(')'); break;
            // CAST rounds; .NET casts discard the fraction.
            case SqlFunction.CastInteger: w.Append("CAST(TRUNC(").Expr(a[0]).Append(") AS integer)"); break;
            case SqlFunction.CastBigInteger: w.Append("CAST(TRUNC(").Expr(a[0]).Append(") AS bigint)"); break;
            case SqlFunction.CastDecimal: w.Append("CAST(").Expr(a[0]).Append(" AS numeric)"); break;
            case SqlFunction.UtcNow: w.Append("now()"); break;
            case SqlFunction.JsonValue:
                w.Append("(jsonb_path_query_first(CAST(").Expr(a[0]).Append(" AS jsonb), CAST(").Expr(a[1]).Append(" AS jsonpath)) #>> '{}')");
                break;
            case SqlFunction.JsonExists:
                w.Append("jsonb_path_exists(CAST(").Expr(a[0]).Append(" AS jsonb), CAST(").Expr(a[1]).Append(" AS jsonpath))");
                break;
            case SqlFunction.JsonContains:
                w.Append("(CAST(").Expr(a[0]).Append(" AS jsonb) @> CAST(").Expr(a[1]).Append(" AS jsonb))");
                break;
            case SqlFunction.FullTextMatch:
                w.Append("(to_tsvector(").Expr(a[0]).Append(") @@ websearch_to_tsquery(").Expr(a[1]).Append("))");
                break;
            case SqlFunction.ArrayContains:
                w.Append("(array_position(").Expr(a[0]).Append(", ").Expr(a[1]).Append(") IS NOT NULL)");
                break;
            case SqlFunction.ArrayContainsAll or SqlFunction.RangeContains: Operator(w, a, " @> "); break;
            case SqlFunction.ArrayContainedBy or SqlFunction.RangeContainedBy: Operator(w, a, " <@ "); break;
            case SqlFunction.ArrayOverlaps or SqlFunction.RangeOverlaps: Operator(w, a, " && "); break;
            case SqlFunction.RangeAdjacent: Operator(w, a, " -|- "); break;
            case SqlFunction.ArrayLength: Call(w, "cardinality", a); break;
            case SqlFunction.RangeIsEmpty: Call(w, "isempty", a); break;
            case SqlFunction.RangeLower: Call(w, "lower", a); break;
            case SqlFunction.RangeUpper: Call(w, "upper", a); break;
            default: base.RenderFunction(w, function); break;
        }
    }

    private static void Operator(SqlWriter w, IReadOnlyList<SqlExpr> arguments, string op) =>
        w.Append('(').Expr(arguments[0]).Append(op).Expr(arguments[1]).Append(')');

    /// <summary>
    /// A date part in UTC. <c>EXTRACT</c> on a <c>timestamptz</c> reads the session time zone, and <c>AT TIME ZONE</c> means
    /// the opposite on a <c>timestamp</c>. The epoch is the same for both (and for <c>date</c> and <c>time</c>), so the
    /// part is taken from the whole seconds since 1970, read as UTC.
    /// </summary>
    private static void Part(SqlWriter w, string part, SqlExpr value) =>
        w.Append("CAST(EXTRACT(").Append(part).Append(" FROM to_timestamp(floor(extract(epoch FROM ").Expr(value)
         .Append("))) AT TIME ZONE 'UTC') AS integer)");

    /// <inheritdoc />
    public override string RenderTruncate(string quotedTable) => "TRUNCATE TABLE " + quotedTable + " RESTART IDENTITY";
}
