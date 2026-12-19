namespace CL.Data.Sql;

// The SQL tree. LINQ translation produces these nodes; SqlRenderer turns them into text through a SqlDialect.
// Both hierarchies are closed, so every switch over them is checked for exhaustiveness (CS8509 is an error):
// adding a node breaks the build until the renderer and every dialect hook handle it.

/// <summary>Binary operators.</summary>
public enum SqlBinaryOperator
{
    /// <summary><c>+</c></summary>
    Add,
    /// <summary><c>-</c></summary>
    Subtract,
    /// <summary><c>*</c></summary>
    Multiply,
    /// <summary><c>/</c> with a fractional result (the translator makes sure an operand is not an integer).</summary>
    Divide,
    /// <summary>Division of two integers that discards the fraction (<c>/</c>; <c>DIV</c> on MySQL).</summary>
    IntegerDivide,
    /// <summary><c>%</c></summary>
    Modulo,
    /// <summary>String concatenation (dialect renders <c>||</c>, <c>+</c> or <c>CONCAT</c>).</summary>
    Concat,
    /// <summary><c>=</c></summary>
    Equal,
    /// <summary><c>&lt;&gt;</c></summary>
    NotEqual,
    /// <summary><c>&lt;</c></summary>
    LessThan,
    /// <summary><c>&lt;=</c></summary>
    LessThanOrEqual,
    /// <summary><c>&gt;</c></summary>
    GreaterThan,
    /// <summary><c>&gt;=</c></summary>
    GreaterThanOrEqual,
    /// <summary><c>AND</c></summary>
    And,
    /// <summary><c>OR</c></summary>
    Or,
}

/// <summary>Unary operators.</summary>
public enum SqlUnaryOperator
{
    /// <summary><c>NOT</c></summary>
    Not,
    /// <summary>Arithmetic negation.</summary>
    Negate,
}

/// <summary>Aggregate functions.</summary>
public enum SqlAggregate
{
    /// <summary><c>COUNT</c> (<c>COUNT(*)</c> without an operand).</summary>
    Count,
    /// <summary><c>SUM</c></summary>
    Sum,
    /// <summary><c>AVG</c></summary>
    Average,
    /// <summary><c>MIN</c></summary>
    Min,
    /// <summary><c>MAX</c></summary>
    Max,
    /// <summary>A row count with a 64-bit result.</summary>
    LongCount,
}

/// <summary>Provider-neutral scalar functions; each dialect renders its own SQL.</summary>
public enum SqlFunction
{
    /// <summary>Lower case.</summary>
    Lower,
    /// <summary>Upper case.</summary>
    Upper,
    /// <summary>Trim both ends.</summary>
    Trim,
    /// <summary>Character length.</summary>
    Length,
    /// <summary>Substring (string, 1-based start, length).</summary>
    Substring,
    /// <summary>Replace (string, find, replacement).</summary>
    Replace,
    /// <summary>First non-null argument.</summary>
    Coalesce,
    /// <summary>Absolute value.</summary>
    Abs,
    /// <summary>Round (value, digits).</summary>
    Round,
    /// <summary>Round down.</summary>
    Floor,
    /// <summary>Round up.</summary>
    Ceiling,
    /// <summary>Smallest argument.</summary>
    Least,
    /// <summary>Largest argument.</summary>
    Greatest,
    /// <summary>Year of a date.</summary>
    Year,
    /// <summary>Month (1-12).</summary>
    Month,
    /// <summary>Day of month.</summary>
    Day,
    /// <summary>Hour (0-23).</summary>
    Hour,
    /// <summary>Minute.</summary>
    Minute,
    /// <summary>Second.</summary>
    Second,
    /// <summary>Day of week, 0 = Sunday (matches <see cref="System.DayOfWeek"/>).</summary>
    DayOfWeek,
    /// <summary>Date part of a date/time.</summary>
    Date,
    /// <summary>Start of the UTC time bucket of (value, bucket seconds).</summary>
    BucketUtc,
    /// <summary>Current UTC time on the server.</summary>
    UtcNow,
    /// <summary>JSON value at a path (document, path).</summary>
    JsonValue,
    /// <summary>True when a JSON path exists (document, path).</summary>
    JsonExists,
    /// <summary>True when a JSON document contains a value (document, value).</summary>
    JsonContains,
    /// <summary>Full-text match (column, search terms).</summary>
    FullTextMatch,

    /// <summary>Bitwise AND of two whole numbers.</summary>
    BitAnd,

    /// <summary>Bitwise OR of two whole numbers.</summary>
    BitOr,

    /// <summary>A string without its leading spaces.</summary>
    TrimStart,

    /// <summary>A string without its trailing spaces.</summary>
    TrimEnd,

    /// <summary>Zero-based position of the second string in the first; -1 when it is not there.</summary>
    IndexOf,
    /// <summary>Native array contains an element (array, value).</summary>
    ArrayContains,
    /// <summary>Native array contains all elements (array, array).</summary>
    ArrayContainsAll,
    /// <summary>Native array is contained by another array.</summary>
    ArrayContainedBy,
    /// <summary>Native arrays overlap.</summary>
    ArrayOverlaps,
    /// <summary>Number of elements in a native array.</summary>
    ArrayLength,
    /// <summary>Native range contains a subtype value or range.</summary>
    RangeContains,
    /// <summary>Native range is contained by another range.</summary>
    RangeContainedBy,
    /// <summary>Native ranges overlap.</summary>
    RangeOverlaps,
    /// <summary>Native ranges are adjacent.</summary>
    RangeAdjacent,
    /// <summary>Native range is empty.</summary>
    RangeIsEmpty,
    /// <summary>Native range lower bound.</summary>
    RangeLower,
    /// <summary>Native range upper bound.</summary>
    RangeUpper,
    /// <summary>A number as a 32-bit integer, truncated toward zero like a C# <c>(int)</c> cast.</summary>
    CastInteger,
    /// <summary>A number as a 64-bit integer, truncated toward zero like a C# <c>(long)</c> cast.</summary>
    CastBigInteger,
    /// <summary>A number as a double, so that dividing it does not discard the fraction.</summary>
    CastDouble,
    /// <summary>A number as a decimal, so that dividing it does not discard the fraction.</summary>
    CastDecimal,
    /// <summary>
    /// Round (value, digits) of a double or float. Dialects that round floats to even, or cannot round them to digits,
    /// round the exact decimal value instead, so the result is the same everywhere: midpoints away from zero.
    /// </summary>
    RoundDouble,
    /// <summary>
    /// Marks a date/time value as a <see cref="System.DateTimeOffset"/> in UTC. Only dialects whose DateTimeOffset values
    /// look different from their DateTime values render anything (SQLite appends <c>+00:00</c>).
    /// </summary>
    UtcOffset,
    /// <summary>
    /// A <see cref="System.TimeSpan"/> column that compares and sorts by duration. Only written for dialects with
    /// <see cref="SqlDialect.IntervalsNeedOrdering"/> (SQLite, where durations are text).
    /// </summary>
    IntervalOrder,
}

/// <summary>Join kinds.</summary>
public enum SqlJoinKind
{
    /// <summary><c>INNER JOIN</c></summary>
    Inner,
    /// <summary><c>LEFT JOIN</c></summary>
    Left,
    /// <summary><c>RIGHT JOIN</c></summary>
    Right,
    /// <summary><c>CROSS JOIN</c> (no condition).</summary>
    Cross,
}

/// <summary>Row lock strength.</summary>
public enum LockMode
{
    /// <summary>Exclusive lock (<c>FOR UPDATE</c>).</summary>
    Update,
    /// <summary>Shared lock (<c>FOR SHARE</c>).</summary>
    Share,
}

/// <summary>What a locking read does when rows are already locked.</summary>
public enum LockWait
{
    /// <summary>Wait for the lock.</summary>
    Wait,
    /// <summary>Fail at once with <c>data.lock_not_acquired</c>.</summary>
    NoWait,
    /// <summary>Skip locked rows (job queues).</summary>
    SkipLocked,
}

/// <summary>A SQL expression.</summary>
public closed record SqlExpr;

/// <summary>A column reference, optionally qualified by a table alias.</summary>
public sealed record ColumnExpr(string Name, string? Table = null) : SqlExpr;

/// <summary>A bound parameter.</summary>
public sealed record ParameterExpr(SqlParameterValue Value) : SqlExpr;

/// <summary>A literal written into the SQL: only numbers and booleans from code constants (never captured values or text).</summary>
public sealed record LiteralExpr(object Value) : SqlExpr;

/// <summary><c>NULL</c>.</summary>
public sealed record NullExpr : SqlExpr
{
    /// <summary>The single instance.</summary>
    public static NullExpr Instance { get; } = new();
}

/// <summary>A binary operation.</summary>
public sealed record BinaryExpr(SqlBinaryOperator Operator, SqlExpr Left, SqlExpr Right) : SqlExpr;

/// <summary>A unary operation.</summary>
public sealed record UnaryExpr(SqlUnaryOperator Operator, SqlExpr Operand) : SqlExpr;

/// <summary><c>IS NULL</c> / <c>IS NOT NULL</c>.</summary>
public sealed record IsNullExpr(SqlExpr Operand, bool Negated = false) : SqlExpr;

/// <summary><c>IN (...)</c>. An empty list renders as always false (or always true when negated).</summary>
public sealed record InListExpr(SqlExpr Operand, IReadOnlyList<SqlExpr> Values, bool Negated = false) : SqlExpr
{
    /// <summary>
    /// Set when the whole list travels as one parameter (<see cref="SqlDialect.PackedList"/>): <see cref="Values"/> then
    /// holds that single parameter, and the list no longer counts against the provider's parameter limit.
    /// </summary>
    public PackedListKind? Packed { get; init; }
}

/// <summary>What a list sent as one parameter holds.</summary>
public enum PackedListKind
{
    /// <summary>Whole numbers that fit a 64-bit signed integer.</summary>
    Integer,

    /// <summary>Strings.</summary>
    Text,

    /// <summary>GUIDs.</summary>
    Guid,
}

/// <summary><c>IN (SELECT ...)</c>.</summary>
public sealed record InSubqueryExpr(SqlExpr Operand, SelectStatement Subquery, bool Negated = false) : SqlExpr;

/// <summary><c>EXISTS (SELECT ...)</c>.</summary>
public sealed record ExistsExpr(SelectStatement Subquery, bool Negated = false) : SqlExpr;

/// <summary><c>LIKE</c> with the dialect's escape character; <paramref name="Pattern"/> is already escaped.</summary>
public sealed record LikeExpr(SqlExpr Operand, SqlExpr Pattern, bool Negated = false) : SqlExpr;

/// <summary>A neutral scalar function.</summary>
public sealed record FunctionExpr(SqlFunction Function, IReadOnlyList<SqlExpr> Arguments) : SqlExpr;

/// <summary>An aggregate; <c>COUNT(*)</c> when <paramref name="Operand"/> is null.</summary>
public sealed record AggregateExpr(SqlAggregate Aggregate, SqlExpr? Operand, bool Distinct = false) : SqlExpr;

/// <summary>One <c>WHEN ... THEN ...</c> arm.</summary>
public sealed record CaseWhen(SqlExpr When, SqlExpr Then);

/// <summary><c>CASE WHEN ... END</c>.</summary>
public sealed record CaseExpr(IReadOnlyList<CaseWhen> Whens, SqlExpr? Else) : SqlExpr;

/// <summary><c>*</c> or <c>alias.*</c>.</summary>
public sealed record StarExpr(string? Table = null) : SqlExpr;

/// <summary>The incoming value of a column in an upsert's update arm (<c>EXCLUDED.col</c>, <c>VALUES(col)</c>, ...).</summary>
public sealed record ExcludedExpr(string Column) : SqlExpr;

/// <summary>A scalar subquery.</summary>
public sealed record SubqueryExpr(SelectStatement Query) : SqlExpr;

/// <summary>A table in a FROM, JOIN or DML target.</summary>
public sealed record TableRef(string Name, string? Schema = null, string? Alias = null)
{
    /// <summary>Select statement rendered as a derived table at this source.</summary>
    internal SelectStatement? Subquery { get; init; }
    /// <summary>Set operator and right-hand query rendered inside the derived table.</summary>
    internal (string Operator, SelectStatement Right)? SetOperation { get; init; }
}

/// <summary>A join.</summary>
public sealed record SqlJoin(SqlJoinKind Kind, TableRef Table, SqlExpr? On);

/// <summary>An ORDER BY item.</summary>
public sealed record OrderItem(SqlExpr Expression, bool Descending = false);

/// <summary>A projected expression with an optional alias.</summary>
public sealed record ProjectionItem(SqlExpr Expression, string? Alias = null);

/// <summary>A locking read clause.</summary>
public sealed record LockClause(LockMode Mode, LockWait Wait = LockWait.Wait);

/// <summary>A column assignment in UPDATE or an upsert's update arm.</summary>
public sealed record SetItem(string Column, SqlExpr Value);

/// <summary>A SQL statement.</summary>
public closed record SqlStatement;

/// <summary><c>SELECT</c>.</summary>
public sealed record SelectStatement(TableRef From) : SqlStatement
{
    /// <summary>Projection; empty means <c>*</c>.</summary>
    public IReadOnlyList<ProjectionItem> Projection { get; init; } = [];
    /// <summary><c>SELECT DISTINCT</c>.</summary>
    public bool Distinct { get; init; }
    /// <summary>Joins.</summary>
    public IReadOnlyList<SqlJoin> Joins { get; init; } = [];
    /// <summary><c>WHERE</c>.</summary>
    public SqlExpr? Where { get; init; }
    /// <summary><c>GROUP BY</c>.</summary>
    public IReadOnlyList<SqlExpr> GroupBy { get; init; } = [];
    /// <summary><c>HAVING</c>.</summary>
    public SqlExpr? Having { get; init; }
    /// <summary><c>ORDER BY</c>.</summary>
    public IReadOnlyList<OrderItem> OrderBy { get; init; } = [];
    /// <summary>Row limit (a parameter, so the SQL text does not change with the value).</summary>
    public SqlExpr? Limit { get; init; }
    /// <summary>Rows to skip.</summary>
    public SqlExpr? Offset { get; init; }
    /// <summary>Locking read.</summary>
    public LockClause? Lock { get; init; }
}

/// <summary><c>INSERT</c> of one or more rows.</summary>
public sealed record InsertStatement(TableRef Table, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<SqlExpr>> Rows) : SqlStatement
{
    /// <summary>Columns to return from the inserted rows (identity, server defaults).</summary>
    public IReadOnlyList<string> Returning { get; init; } = [];

    /// <summary>True when the rows bring their own values for the table's identity column (SQL Server needs IDENTITY_INSERT).</summary>
    public bool ExplicitIdentity { get; init; }

    /// <summary>Read the returned columns with a query after the insert instead of RETURNING/OUTPUT (single-row inserts).</summary>
    public bool ReadBack { get; init; }

    /// <summary>With <see cref="ReadBack"/>: the inserted row; null is the row with the identity just generated.</summary>
    public SqlExpr? ReadBackWhere { get; init; }
}

/// <summary><c>UPDATE</c>.</summary>
public sealed record UpdateStatement(TableRef Table, IReadOnlyList<SetItem> Set) : SqlStatement
{
    /// <summary><c>WHERE</c>.</summary>
    public SqlExpr? Where { get; init; }
    /// <summary>Columns to return from the updated rows.</summary>
    public IReadOnlyList<string> Returning { get; init; } = [];

    /// <summary>When set, the returned columns are read by a query for this row after the update instead of RETURNING/OUTPUT.</summary>
    public SqlExpr? ReadBackWhere { get; init; }
}

/// <summary><c>DELETE</c>.</summary>
public sealed record DeleteStatement(TableRef Table) : SqlStatement
{
    /// <summary><c>WHERE</c>.</summary>
    public SqlExpr? Where { get; init; }
    /// <summary>Most rows to delete (batched deletes); rendered by the dialect.</summary>
    public SqlExpr? Limit { get; init; }
    /// <summary>Which rows a limited delete takes first (with <see cref="Limit"/> only).</summary>
    public IReadOnlyList<OrderItem> OrderBy { get; init; } = [];
    /// <summary>Key columns used when the dialect emulates a limited delete through a key subquery.</summary>
    public IReadOnlyList<string> KeyColumns { get; init; } = [];
}

/// <summary>
/// Insert, or update/ignore on a key conflict. The dialect decides how to express it (native upsert or a
/// transactional emulation).
/// </summary>
public sealed record UpsertStatement(InsertStatement Insert, IReadOnlyList<string> ConflictColumns) : SqlStatement
{
    /// <summary>Assignments on conflict; empty with <see cref="IgnoreOnConflict"/> means "do nothing".</summary>
    public IReadOnlyList<SetItem> UpdateSet { get; init; } = [];
    /// <summary>Insert only when no row with the key exists (insert-ignore).</summary>
    public bool IgnoreOnConflict { get; init; }

    /// <summary>
    /// When set, the conflict update only applies to an existing row whose value in this column equals the new row's
    /// (the tenant column): an upsert can never change another tenant's row.
    /// </summary>
    public string? GuardColumn { get; init; }

    /// <summary>
    /// Set when an insert that ends as a duplicate would still use up a value of a generated identity narrower than 64
    /// bits. A dialect whose upsert attempts the insert first (MySQL) then looks for the row before it inserts.
    /// </summary>
    public bool CheckBeforeInsert { get; init; }
}
