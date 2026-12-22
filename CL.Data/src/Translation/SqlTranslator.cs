using System.Linq.Expressions;
using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.Mapping.Conversion;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.Translation;

/// <summary>
/// Translates LINQ lambdas to the SQL tree. Parts that do not depend on the lambda's parameters are evaluated
/// once and bound as parameters; parts that do must translate, or the whole translation fails with
/// <c>data.translation_failed</c>. Nothing that touches a column is ever evaluated on the client.
/// </summary>
public static class SqlTranslator
{
    private const int PredicateMode = 1;
    private const int ValueMode = 2;

    /// <summary>Translates a condition (WHERE, HAVING, ON).</summary>
    public static Result<SqlExpr> TranslatePredicate(LambdaExpression lambda, TranslationScope scope)
    {
        ArgumentNullException.ThrowIfNull(lambda);
        return Run(lambda.Body, scope, PredicateMode);
    }

    /// <summary>Translates a value (projection, ORDER BY, SET).</summary>
    public static Result<SqlExpr> TranslateValue(LambdaExpression lambda, TranslationScope scope)
    {
        ArgumentNullException.ThrowIfNull(lambda);
        return Run(lambda.Body, scope, ValueMode);
    }

    /// <summary>Translates a value expression whose parameters are bound in <paramref name="scope"/> (a part of a larger lambda).</summary>
    public static Result<SqlExpr> TranslateValue(Expression body, TranslationScope scope) =>
        Run(body, scope, ValueMode);

    /// <summary>
    /// True when the SQL of <paramref name="body"/> is an integer (its .NET type, or a cast of one to double or decimal),
    /// so an average over it needs promoting first.
    /// </summary>
    internal static bool IsIntegerValued(Expression body, TranslationScope scope) =>
        new ExpressionTranslator(scope).MayBeIntegerSql(body, dynamicDecimals: false);

    /// <summary>
    /// Set while a compiled query is planned (on this thread; planning is synchronous): every translation records into
    /// this recorder, reads the compiled-query arguments symbolically and bypasses the plan cache.
    /// </summary>
    [ThreadStatic] internal static PlanRecorder? Compiling;

    /// <summary>
    /// <paramref name="expression"/> where it is ordered or compared by size. Durations get
    /// <see cref="SqlFunction.IntervalOrder"/> on dialects whose stored form sorts differently (SQLite).
    /// </summary>
    internal static SqlExpr Ordered(SqlExpr expression, Type type, SqlDialect dialect) =>
        dialect.IntervalsNeedOrdering && (Nullable.GetUnderlyingType(type) ?? type) == typeof(TimeSpan)
            ? new FunctionExpr(SqlFunction.IntervalOrder, [expression])
            : expression;

    /// <summary>Translates an ORDER BY key or the operand of MIN and MAX (see <see cref="Ordered"/>).</summary>
    internal static Result<SqlExpr> TranslateOrdered(LambdaExpression lambda, TranslationScope scope)
    {
        var value = TranslateValue(lambda, scope);
        return value.IsFailure ? value : Ordered(value.Value!, Unconverted(lambda.Body).Type, scope.Dialect);
    }

    /// <summary>Translates the operand of SUM and AVG, which must be a number to the database.</summary>
    internal static Result<SqlExpr> TranslateNumber(LambdaExpression lambda, TranslationScope scope)
    {
        try
        {
            new ExpressionTranslator(scope).RequireNumber(lambda.Body);
        }
        catch (TranslationException ex)
        {
            return DataErrors.TranslationFailed(ex.Message, ex.Details ?? lambda.Body.ToString());
        }
        return TranslateValue(lambda, scope);
    }

    // x => (object)x.Duration: the type the column has, not the one the key was boxed to.
    private static Expression Unconverted(Expression body)
    {
        while (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert) body = convert.Operand;
        return body;
    }

    internal static Result<SqlExpr> TranslateAssignment(Expression body, TranslationScope scope, ColumnMap target) =>
        Run(body, scope, ValueMode, target);

    private static Result<SqlExpr> Run(Expression body, TranslationScope scope, int mode, ColumnMap? target = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(scope);

        if (Compiling is { } compiling)
        {
            try
            {
                var translator = new ExpressionTranslator(scope) { Recorder = compiling };
                return mode == PredicateMode ? translator.Predicate(body) : translator.Value(body, target);
            }
            catch (TranslationException ex)
            {
                return DataErrors.TranslationFailed(ex.Message, ex.Details ?? body.ToString());
            }
        }

        // Plan cache: the same shape with new captured values is bound, not translated.
        UInt128? key = null;
        ShapeHasher? hasher = null;
        if (QueryPlanCache.Enabled && target is null)
        {
            hasher = ShapeHasher.ForThread();
            key = hasher.Compute(body, scope, mode);
            if (key is { } k && QueryPlanCache.TryGet(k, hasher.Slots, out var cached)) return cached;
            if (key is null) QueryPlanCache.CountMiss();
        }

        var recorder = key is null ? null : new PlanRecorder();
        IReadOnlyList<ConstantExpression> slots = key is null ? [] : [.. hasher!.Slots];   // the hasher is reused by nested translations
        try
        {
            var translator = new ExpressionTranslator(scope) { Recorder = recorder };
            var result = mode == PredicateMode ? translator.Predicate(body) : translator.Value(body, target);
            if (key is { } k && recorder!.Build(result, slots) is { } variant) QueryPlanCache.Add(k, variant);
            return result;
        }
        catch (TranslationException ex)
        {
            return DataErrors.TranslationFailed(ex.Message, ex.Details ?? body.ToString());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Evaluating a captured value threw (for example a null reference in the caller's code).
            return DataErrors.TranslationFailed($"Evaluating a value in the expression failed: {ex.GetType().Name}.", $"{body} — {ex.Message}");
        }
    }
}

/// <summary>The recursive translator. One instance per translation.</summary>
internal sealed partial class ExpressionTranslator(TranslationScope scope)
{
    /// <summary>Most values in one IN list before it is split into OR'ed lists.</summary>
    public int MaxInListValues { get; init; } = 1000;

    /// <summary>Records captured-value reads for the plan cache (null when the shape is not cached).</summary>
    public PlanRecorder? Recorder { get; init; }

    // ── Captured values (every client-side evaluation goes through these, so cached plans can replay it) ──

    // Guard facts: compact numbers, so checking a cached plan allocates nothing.
    private static readonly Func<object?, long> IsNullFact = static v => v is null ? 1 : 0;
    private static readonly Func<object?, long> IsStringFact = static v => v is string ? 1 : 0;
    private static readonly Func<object?, long> InShapeFact = static v => v is InValues i ? i.Values.Count * 2L + (i.HasNull ? 1 : 0) : -1;
    private static readonly Func<object?, long> NullPatternFact = static v =>
    {
        // Which items of a params array are null: a bit mask plus the count (up to 56 items; longer lists are not cached).
        if (v is not List<object?> list) return -1;
        if (list.Count > 56) return PlanRecorder.Uncacheable;
        long mask = list.Count;
        for (var i = 0; i < list.Count; i++)
            if (list[i] is null) mask |= 1L << (i + 7);
        return mask;
    };

    private (object? Value, int Root) Evaluate(Expression expression, RootKind kind = RootKind.Raw) =>
        Recorder is { } recorder ? recorder.Evaluate(expression, kind) : (PlanRecorder.Shape(ValueEvaluator.Evaluate(expression), kind), -1);

    private void Guard(int root, Func<object?, long> fact, object? value)
    {
        if (root >= 0) Recorder!.Guard(root, fact, fact(value));
    }

    /// <summary>A parameter computed from a root value by <paramref name="binder"/> (given the whole shaped root value).</summary>
    private ParameterExpr Slot(int root, object? rootValue, Func<object?, SqlParameterValue> binder)
    {
        var parameter = new ParameterExpr(binder(rootValue));
        if (root >= 0) Recorder!.Slot(parameter, root, binder);
        return parameter;
    }

    // ── Entry points ────────────────────────────────────────────────────────

    /// <summary>Translates an expression used as a condition: bare boolean values become <c>value = TRUE</c>.</summary>
    public SqlExpr Predicate(Expression expression) => AsPredicate(Value(expression));

    /// <summary>Translates an expression used as a value.</summary>
    public SqlExpr Value(Expression expression) => Value(expression, null);

    internal SqlExpr Value(Expression expression, ColumnMap? context)
    {
        if (!DependsOnParameters(expression)) return Evaluated(expression, context);

        return expression switch
        {
            MemberExpression member => Member(member),
            BinaryExpression binary => Binary(binary),
            UnaryExpression unary => Unary(unary, context),
            ConditionalExpression conditional => new CaseExpr(
                [new CaseWhen(Predicate(conditional.Test), Value(conditional.IfTrue, context))],
                Value(conditional.IfFalse, context)),
            MethodCallExpression call => Method(call),
            _ => throw Unsupported($"Expression '{expression.NodeType}' cannot be translated to SQL."),
        };
    }

    // ── Values and columns ──────────────────────────────────────────────────

    /// <summary>A value computed on the client: numeric/bool code constants inline, null as NULL, everything else a parameter.</summary>
    private SqlExpr Evaluated(Expression expression, ColumnMap? context)
    {
        if (expression is ConstantExpression { Value: { } constant } && IsInlineLiteral(constant) && context?.Converter is null)
            return new LiteralExpr(constant);

        var (value, root) = Evaluate(expression);
        Guard(root, IsNullFact, value);
        return value is null ? NullExpr.Instance : Slot(root, value, v => SqlParameterValue.ForColumn(v, context));
    }

    private static bool IsInlineLiteral(object value) =>
        value is bool or int or long or short or byte or sbyte or uint or ulong or ushort or decimal
        || (value is double d && double.IsFinite(d)) || (value is float f && float.IsFinite(f));   // SQL has no literal for infinity or NaN

    private SqlExpr Member(MemberExpression member)
    {
        if (GroupMember(member) is { } groupMember) return groupMember;
        if (ColumnOf(member) is { } column) return column.Sql;

        // Nullable<T>.Value and .HasValue on a column.
        if (member.Expression is not null && Nullable.GetUnderlyingType(member.Expression.Type) is not null)
        {
            if (member.Member.Name == nameof(Nullable<int>.Value)) return Value(member.Expression);
            if (member.Member.Name == nameof(Nullable<int>.HasValue)) return new IsNullExpr(Value(member.Expression), Negated: true);
        }

        if (member.Expression is not null && MemberFunction(member) is { } function) return function;

        throw Unsupported($"Member '{member.Member.DeclaringType?.Name}.{member.Member.Name}' cannot be translated to SQL.");
    }

    /// <summary>Property access on a date/time or string column (<c>x.CreatedAt.Year</c>, <c>x.Name.Length</c>).</summary>
    private SqlExpr? MemberFunction(MemberExpression member)
    {
        var owner = member.Expression!;
        var type = Nullable.GetUnderlyingType(owner.Type) ?? owner.Type;
        if (type == typeof(string) && member.Member.Name == nameof(string.Length))
            return Function(SqlFunction.Length, owner);
        if (type != typeof(DateTime) && type != typeof(DateTimeOffset) && type != typeof(DateOnly)) return null;

        return member.Member.Name switch
        {
            nameof(DateTime.Year) => Function(SqlFunction.Year, owner),
            nameof(DateTime.Month) => Function(SqlFunction.Month, owner),
            nameof(DateTime.Day) => Function(SqlFunction.Day, owner),
            nameof(DateTime.Hour) => Function(SqlFunction.Hour, owner),
            nameof(DateTime.Minute) => Function(SqlFunction.Minute, owner),
            nameof(DateTime.Second) => Function(SqlFunction.Second, owner),
            nameof(DateTime.DayOfWeek) => Function(SqlFunction.DayOfWeek, owner),
            nameof(DateTime.Date) => Function(SqlFunction.Date, owner),
            _ => null,
        };
    }

    private FunctionExpr Function(SqlFunction function, params ReadOnlySpan<Expression> arguments)
    {
        var args = new SqlExpr[arguments.Length];
        for (var i = 0; i < args.Length; i++) args[i] = Value(arguments[i]);
        return new FunctionExpr(function, args);
    }

    /// <summary>A column reference for <paramref name="expression"/> (through conversions), or null.</summary>
    private (SqlExpr Sql, ColumnMap Column)? ColumnOf(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
            expression = convert.Operand;
        if (expression is not MemberExpression member) return null;
        var owner = member.Expression;
        while (owner is MemberExpression parent) owner = parent.Expression;
        if (owner is not ParameterExpression parameter) return null;
        if (scope.TableOf(parameter) is not { } table) return null;

        var path = member.Member.Name;
        for (var nested = member.Expression as MemberExpression; nested is not null; nested = nested.Expression as MemberExpression)
            path = nested.Member.Name + "." + path;
        var column = table.Map.FindProperty(path);
        if (column is null && member.Expression is not ParameterExpression) return null;
        if (column is null) throw Unsupported($"'{table.Map.ClrType.Name}.{path}' is not a mapped column.");
        var name = table.Map.GetNames(scope.Policy).Of(column);
        return (new ColumnExpr(name, table.Alias), column);
    }

    private ColumnMap? ContextColumn(Expression expression) => ColumnOf(expression)?.Column;

    private static bool IsWholeNumber(Type type)
    {
        type = NonNullable(type);
        return type.IsEnum || type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte)
            || type == typeof(sbyte) || type == typeof(ushort) || type == typeof(uint);
    }

    /// <summary>The first key column of the row bound to <paramref name="expression"/> when it is a table parameter, or null.</summary>
    private ColumnExpr? RowKey(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } convert)
            expression = convert.Operand;
        if (expression is not ParameterExpression parameter || scope.TableOf(parameter) is not { } table) return null;
        if (table.Map.Key.IsEmpty) throw Unsupported($"'{table.Map.ClrType.Name}' has no key to test against null.");
        return new ColumnExpr(table.Map.GetNames(scope.Policy).Of(table.Map.Key.Columns[0]), table.Alias);
    }

    // ── Operators ───────────────────────────────────────────────────────────

    private SqlExpr Binary(BinaryExpression binary)
    {
        var left = binary.Left;
        var right = binary.Right;

        switch (binary.NodeType)
        {
            case ExpressionType.AndAlso:
                return new BinaryExpr(SqlBinaryOperator.And, Predicate(left), Predicate(right));
            case ExpressionType.OrElse:
                return new BinaryExpr(SqlBinaryOperator.Or, Predicate(left), Predicate(right));
            case ExpressionType.And when IsBool(left.Type):
                return new BinaryExpr(SqlBinaryOperator.And, Predicate(left), Predicate(right));
            case ExpressionType.Or when IsBool(left.Type):
                return new BinaryExpr(SqlBinaryOperator.Or, Predicate(left), Predicate(right));
            case ExpressionType.Coalesce:
            {
                var context = ContextColumn(left) ?? ContextColumn(right);
                return new FunctionExpr(SqlFunction.Coalesce, [Value(left, context), Value(right, context)]);
            }
            case ExpressionType.And or ExpressionType.Or when IsWholeNumber(left.Type) && IsWholeNumber(right.Type):
            {
                // (x.Flags & 4) != 0: flags and bit masks.
                var context = ContextColumn(left) ?? ContextColumn(right);
                return new FunctionExpr(binary.NodeType == ExpressionType.And ? SqlFunction.BitAnd : SqlFunction.BitOr, [Value(left, context), Value(right, context)]);
            }
            case ExpressionType.Equal or ExpressionType.NotEqual:
                return Equality(left, right, binary.NodeType == ExpressionType.NotEqual);
            case ExpressionType.Divide when Division(binary) is { } division:
                return division;
        }

        var op = binary.NodeType switch
        {
            ExpressionType.Add or ExpressionType.AddChecked when binary.Type == typeof(string) => SqlBinaryOperator.Concat,
            ExpressionType.Add or ExpressionType.AddChecked => SqlBinaryOperator.Add,
            ExpressionType.Subtract or ExpressionType.SubtractChecked => SqlBinaryOperator.Subtract,
            ExpressionType.Multiply or ExpressionType.MultiplyChecked => SqlBinaryOperator.Multiply,
            ExpressionType.Divide => SqlBinaryOperator.Divide,
            ExpressionType.Modulo => SqlBinaryOperator.Modulo,
            ExpressionType.LessThan => SqlBinaryOperator.LessThan,
            ExpressionType.LessThanOrEqual => SqlBinaryOperator.LessThanOrEqual,
            ExpressionType.GreaterThan => SqlBinaryOperator.GreaterThan,
            ExpressionType.GreaterThanOrEqual => SqlBinaryOperator.GreaterThanOrEqual,
            _ => throw Unsupported($"Operator '{binary.NodeType}' cannot be translated to SQL."),
        };

        if (op is SqlBinaryOperator.Add or SqlBinaryOperator.Subtract or SqlBinaryOperator.Multiply or SqlBinaryOperator.Divide or SqlBinaryOperator.Modulo)
        {
            RequireNumber(left);
            RequireNumber(right);
        }
        else RequireSameForm(left, right);
        var ctx = ContextColumn(left) ?? ContextColumn(right);
        if (op is SqlBinaryOperator.Add or SqlBinaryOperator.Subtract or SqlBinaryOperator.Multiply && NonNullable(binary.Type) is { } wide
            && (wide == typeof(long) || wide == typeof(ulong)))
        {
            // (long)x.Quantity * x.Cents: without the cast the database multiplies two 32-bit integers and overflows.
            // An operand that is 64-bit in the database (a long column, a bound long) already widens the operation; a
            // literal does not (1000 is a 32-bit integer in SQL).
            static bool Wide(Expression e, SqlExpr sql) =>
                sql is ParameterExpr || (sql is not LiteralExpr && e is not UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked });
            var (l, r) = (Value(left, ctx), Value(right, ctx));
            return Wide(left, l) || Wide(right, r) ? new BinaryExpr(op, l, r) : new BinaryExpr(op, WidenInteger(left, l), WidenInteger(right, r));
        }
        if (op == SqlBinaryOperator.Modulo && IsFractional(NonNullable(binary.Type))
            && scope.Dialect.RewritesModulo(NonNullable(binary.Type) != typeof(decimal)))
        {
            // The remainder as .NET computes it, for databases whose % takes integers only: a - trunc(a / b) * b.
            var (a, b) = (Value(left, ctx), Value(right, ctx));
            var quotient = new FunctionExpr(SqlFunction.CastBigInteger, [new BinaryExpr(SqlBinaryOperator.Divide,
                new FunctionExpr(NonNullable(binary.Type) == typeof(decimal) ? SqlFunction.CastDecimal : SqlFunction.CastDouble, [a]), b)]);
            return new BinaryExpr(SqlBinaryOperator.Subtract, a, new BinaryExpr(SqlBinaryOperator.Multiply, quotient, b));
        }
        if (op == SqlBinaryOperator.Concat) return new BinaryExpr(op, ConcatOperand(Value(left, ctx)), ConcatOperand(Value(right, ctx)));
        var size = op is SqlBinaryOperator.LessThan or SqlBinaryOperator.LessThanOrEqual or SqlBinaryOperator.GreaterThan or SqlBinaryOperator.GreaterThanOrEqual;
        return new BinaryExpr(op, size ? SqlTranslator.Ordered(Value(left, ctx), left.Type, scope.Dialect) : Value(left, ctx), Value(right, ctx));
    }

    // In .NET a null string concatenates as "": in SQL a NULL operand makes the whole result NULL (|| and MySQL's CONCAT).
    private static SqlExpr ConcatOperand(SqlExpr operand) => operand switch
    {
        LiteralExpr => operand,   // a parameter may be null on a later run of the same plan
        BinaryExpr { Operator: SqlBinaryOperator.Concat } => operand,   // its own operands are covered
        FunctionExpr { Function: SqlFunction.Coalesce } => operand,
        _ => new FunctionExpr(SqlFunction.Coalesce, [operand, new ParameterExpr(SqlParameterValue.Of(""))]),
    };

    private SqlExpr Equality(Expression left, Expression right, bool negated)
    {
        // Comparing with null (a literal, or a captured value that is null now) is IS [NOT] NULL.
        // A whole row compared with null (the optional side of a LEFT JOIN) tests its first key column: a matched row
        // always has one, so "o == null" means "no row matched".
        if (IsNullValue(right)) return new IsNullExpr(RowKey(left) ?? Value(left), negated);
        if (IsNullValue(left)) return new IsNullExpr(RowKey(right) ?? Value(right), negated);

        RequireSameForm(left, right);
        var ctx = ContextColumn(left) ?? ContextColumn(right);
        var l = Value(left, ctx);
        var r = Value(right, ctx);
        if (IsBool(left.Type)) { l = AsBooleanValue(l); r = AsBooleanValue(r); }
        return new BinaryExpr(negated ? SqlBinaryOperator.NotEqual : SqlBinaryOperator.Equal, l, r);
    }

    // A type stored in a form of its own (Int128 as bytes) is no number to the database.
    internal void RequireNumber(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } cast) expression = cast.Operand;
        if (ContextColumn(expression)?.Converter is BuiltInConverter { IsNumber: false } form)
            throw Unsupported($"The database cannot calculate with {form.ModelType.Name}, which is stored as {form.StoreDataType}; compare or sort it, or calculate in C#.");
    }

    private void RequireSameForm(Expression left, Expression right)
    {
        if (ContextColumn(left) is not { } a || ContextColumn(right) is not { } b) return;
        var (x, y) = (a.Converter as BuiltInConverter, b.Converter as BuiltInConverter);
        if (!ReferenceEquals(x, y) && (x is { IsNumber: false } || y is { IsNumber: false }))
            throw Unsupported($"Columns of the types {a.ValueType.Name} and {b.ValueType.Name} are stored differently and cannot be compared in the database.");
    }

    private bool IsNullValue(Expression expression)
    {
        if (expression is ConstantExpression { Value: null }) return true;
        if (expression.Type.IsValueType && Nullable.GetUnderlyingType(expression.Type) is null) return false;
        if (DependsOnParameters(expression)) return false;
        var (value, root) = Evaluate(expression);
        Guard(root, IsNullFact, value);
        return value is null;
    }

    private SqlExpr Number(Expression expression, ColumnMap? context = null)
    {
        RequireNumber(expression);
        return Value(expression, context);
    }

    private SqlExpr Unary(UnaryExpression unary, ColumnMap? context) => unary.NodeType switch
    {
        ExpressionType.Not when IsBool(unary.Operand.Type) => Negate(Predicate(unary.Operand)),
        ExpressionType.Negate or ExpressionType.NegateChecked => new UnaryExpr(SqlUnaryOperator.Negate, Number(unary.Operand, context)),
        ExpressionType.Convert or ExpressionType.ConvertChecked => Conversion(unary, context),
        ExpressionType.TypeAs => Value(unary.Operand, context),
        ExpressionType.UnaryPlus => Value(unary.Operand, context),
        _ => throw Unsupported($"Operator '{unary.NodeType}' cannot be translated to SQL."),
    };

    // ── Numbers: SQL must compute what .NET computes ────────────────────────

    private static Type NonNullable(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static bool IsFractional(Type type) => type == typeof(double) || type == typeof(float) || type == typeof(decimal);

    /// <summary>
    /// A cast. Only a narrowing cast from a fractional number to an integer changes the value (<c>(int)x.Price</c> discards
    /// the fraction); every other cast leaves the SQL as it is, and division looks at the operand types itself.
    /// </summary>
    private SqlExpr Conversion(UnaryExpression unary, ColumnMap? context)
    {
        var operand = Value(unary.Operand, context);
        var to = NonNullable(unary.Type);
        if (!IsFractional(NonNullable(unary.Operand.Type)) || !EntityMap.IsInteger(to)) return operand;
        var wide = to == typeof(long) || to == typeof(ulong) || to == typeof(uint);
        return new FunctionExpr(wide ? SqlFunction.CastBigInteger : SqlFunction.CastInteger, [operand]);
    }

    /// <summary>
    /// Numeric division as .NET does it: between integers the fraction is discarded; with a double, float or decimal
    /// result at least one operand is not an integer in SQL either. Null for other operand types.
    /// </summary>
    private SqlExpr? Division(BinaryExpression binary)
    {
        var type = NonNullable(binary.Type);
        var integer = EntityMap.IsInteger(type);
        if (!integer && !IsFractional(type)) return null;

        var context = ContextColumn(binary.Left) ?? ContextColumn(binary.Right);
        var left = Value(binary.Left, context);
        var right = Value(binary.Right, context);
        if (integer) return new BinaryExpr(SqlBinaryOperator.IntegerDivide, left, right);

        left = FractionalLiteral(left);
        right = FractionalLiteral(right);
        var dynamic = scope.Dialect.IntegralDecimalsAreIntegers;
        // A double literal is written as a decimal number (7.0), so with an integer on the other side the database would
        // divide as decimals, with a few digits of scale (MySQL four, SQL Server six).
        var floating = type != typeof(decimal);
        if (IsIntegerSql(left, binary.Left, dynamic, floating) && IsIntegerSql(right, binary.Right, dynamic, floating))
            left = new FunctionExpr(type == typeof(decimal) ? SqlFunction.CastDecimal : SqlFunction.CastDouble, [left]);
        return new BinaryExpr(SqlBinaryOperator.Divide, left, right);
    }

    /// <summary>
    /// <paramref name="sql"/> as a 64-bit integer when <paramref name="expression"/> is a cast of a smaller integer to
    /// <c>long</c>: other casts are not written into the SQL, but this one decides whether arithmetic and SUM overflow.
    /// </summary>
    internal static SqlExpr WidenInteger(Expression expression, SqlExpr sql)
    {
        if (expression is not UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } cast) return sql;
        if (sql is ParameterExpr or LiteralExpr or NullExpr) return sql;
        var to = NonNullable(cast.Type);
        var from = NonNullable(cast.Operand.Type);
        if (to != typeof(long) && to != typeof(ulong)) return sql;
        var small = from == typeof(int) || from == typeof(short) || from == typeof(byte) || from == typeof(sbyte) || from == typeof(ushort) || from == typeof(uint);
        return small ? new FunctionExpr(SqlFunction.CastBigInteger, [sql]) : sql;
    }

    /// <summary>A whole decimal literal (<c>2m</c> is written <c>2</c>, an integer in SQL) with a fraction digit: <c>2.0</c>.</summary>
    private static SqlExpr FractionalLiteral(SqlExpr expression) =>
        expression is LiteralExpr { Value: decimal { Scale: 0 } value } ? new LiteralExpr(value + 0.0m) : expression;

    private bool IsIntegerSql(SqlExpr sql, Expression expression, bool dynamicDecimals, bool floatingResult = false) =>
        sql is LiteralExpr literal ? floatingResult || literal.Value is not (double or float or decimal) : MayBeIntegerSql(expression, dynamicDecimals);

    /// <summary>
    /// True when the SQL of <paramref name="expression"/> can be an integer although its .NET type may be fractional:
    /// casts to double or decimal are not written into the SQL, so <c>(double)x.Done</c> is still an integer column.
    /// With <paramref name="dynamicDecimals"/> a decimal column or parameter counts too (SQLite stores 7.00 as the integer 7).
    /// </summary>
    internal bool MayBeIntegerSql(Expression expression, bool dynamicDecimals)
    {
        var type = NonNullable(expression.Type);
        if (EntityMap.IsInteger(type) || type.IsEnum) return true;
        if (!IsFractional(type)) return false;
        var decimals = type == typeof(decimal) && dynamicDecimals;
        if (!DependsOnParameters(expression))
            return expression is ConstantExpression { Value: decimal constant } ? constant.Scale == 0 : decimals;

        bool May(Expression e) => MayBeIntegerSql(e, dynamicDecimals);
        switch (expression)
        {
            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.Negate
                or ExpressionType.NegateChecked or ExpressionType.UnaryPlus } unary:
                return May(unary.Operand);
            case BinaryExpression { NodeType: ExpressionType.Divide }:
                return false;
            case BinaryExpression { NodeType: ExpressionType.Add or ExpressionType.AddChecked or ExpressionType.Subtract
                or ExpressionType.SubtractChecked or ExpressionType.Multiply or ExpressionType.MultiplyChecked
                or ExpressionType.Modulo or ExpressionType.Coalesce or ExpressionType.And or ExpressionType.Or } binary:
                return May(binary.Left) && May(binary.Right);
            case ConditionalExpression conditional:
                return May(conditional.IfTrue) && May(conditional.IfFalse);
            case MemberExpression { Member.Name: nameof(Nullable<int>.Value), Expression: { } owner } when Nullable.GetUnderlyingType(owner.Type) is not null:
                return May(owner);
            case MethodCallExpression call when call.Method.DeclaringType == typeof(Math) || call.Method.DeclaringType == typeof(MathF):
                return call.Method.Name switch
                {
                    nameof(Math.Abs) or nameof(Math.Round) => May(call.Arguments[0]),
                    nameof(Math.Min) or nameof(Math.Max) => May(call.Arguments[0]) && May(call.Arguments[1]),
                    nameof(Math.Floor) or nameof(Math.Ceiling) => dynamicDecimals || May(call.Arguments[0]),
                    _ => decimals,
                };
            case MethodCallExpression { Method.Name: "Sum" or "Min" or "Max", Arguments: [var selector] } call
                when scope.Group is { } group && call.Object == group.Parameter:
            {
                while (selector is UnaryExpression { NodeType: ExpressionType.Quote } quote) selector = quote.Operand;
                return selector is LambdaExpression lambda ? May(lambda.Body) : decimals;
            }
            default:
                return decimals;
        }
    }

    private static SqlExpr Negate(SqlExpr predicate) => predicate switch
    {
        IsNullExpr isNull => isNull with { Negated = !isNull.Negated },
        InListExpr inList => inList with { Negated = !inList.Negated },
        InSubqueryExpr inSub => inSub with { Negated = !inSub.Negated },
        ExistsExpr exists => exists with { Negated = !exists.Negated },
        LikeExpr like => like with { Negated = !like.Negated },
        _ => new UnaryExpr(SqlUnaryOperator.Not, predicate),
    };

    // ── Boolean positions ───────────────────────────────────────────────────

    /// <summary>Makes a boolean value usable as a condition: <c>col</c> → <c>col = TRUE</c>.</summary>
    internal static SqlExpr AsPredicate(SqlExpr expression) => IsPredicateNode(expression)
        ? expression
        : new BinaryExpr(SqlBinaryOperator.Equal, expression, new LiteralExpr(true));

    /// <summary>A predicate used where a boolean value is compared (<c>(a &gt; b) == flag</c>) becomes a CASE.</summary>
    private static SqlExpr AsBooleanValue(SqlExpr expression) => IsPredicateNode(expression)
        ? new CaseExpr([new CaseWhen(expression, new LiteralExpr(true))], new LiteralExpr(false))
        : expression;

    internal static bool IsPredicateNode(SqlExpr expression) => SqlPredicates.IsPredicate(expression);

    private static bool IsBool(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(bool);

    // ── Helpers ─────────────────────────────────────────────────────────────

    private bool DependsOnParameters(Expression expression) => ParameterDependency.DependsOn(expression, scope.Parameters);

    private static TranslationException Unsupported(string message) => new(message);
}
