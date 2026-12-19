using System.Collections;
using System.Linq.Expressions;
using CL.Data.Sql;

namespace CL.Data.Translation;

internal sealed partial class ExpressionTranslator
{
    private SqlExpr Method(MethodCallExpression call)
    {
        if (GroupAggregate(call) is { } aggregate) return aggregate;

        var method = call.Method;
        var declaring = method.DeclaringType;
        var args = call.Arguments;

        // Collection membership: list.Contains(x.Col), Enumerable.Contains(list, x.Col),
        // and C# 14's MemoryExtensions.Contains(span, x.Col) for arrays.
        if (method.Name == nameof(Enumerable.Contains))
        {
            if (call.Object is { } receiver && receiver.Type != typeof(string) && args.Count == 1
                && typeof(IEnumerable).IsAssignableFrom(receiver.Type))   // a range or other type with its own Contains is not a list
                return InList(receiver, args[0]);
            if (call.Object is null && args.Count == 2 && (declaring == typeof(Enumerable) || declaring == typeof(MemoryExtensions)
                    || declaring == typeof(Queryable)))
                return InList(args[0], args[1]);
            // C# 14+ binds some element types (nullable, enums) to Contains(span, value, IEqualityComparer? comparer = null).
            if (call.Object is null && args.Count == 3 && (declaring == typeof(MemoryExtensions) || declaring == typeof(Enumerable))
                && args[2] is ConstantExpression { Value: null })
                return InList(args[0], args[1]);
        }

        if (scope.Dialect.TryGetQueryFunction(method, out var providerFunction))
            return Function(providerFunction, args.ToArray());
        if (declaring == typeof(SqlFn.Array)) return ArrayMethod(call);
        if (declaring == typeof(SqlFn.Range)) return RangeMethod(call);
        if (declaring == typeof(SqlFn) || declaring == typeof(SqlFn.Json) || declaring == typeof(SqlFn.FullText))
            return SqlFnMethod(call);
        if (declaring == typeof(string)) return StringMethod(call);
        if (declaring == typeof(Math) || declaring == typeof(MathF)) return MathMethod(call);

        // x.Flags.HasFlag(Flag.A): every bit of the flag is set.
        if (method.Name == nameof(Enum.HasFlag) && declaring == typeof(Enum) && call.Object is not null && args.Count == 1)
        {
            var flag = args[0] is UnaryExpression { NodeType: ExpressionType.Convert } boxed ? boxed.Operand : args[0];
            var context = ContextColumn(call.Object);
            var (value, mask) = (Value(call.Object, context), Value(flag, context));
            return new BinaryExpr(SqlBinaryOperator.Equal, new FunctionExpr(SqlFunction.BitAnd, [value, mask]), mask);
        }

        // a.Equals(b) / object.Equals(a, b)
        if (method.Name == nameof(Equals) && method.ReturnType == typeof(bool))
        {
            if (call.Object is not null && args.Count == 1) return Equality(call.Object, args[0], negated: false);
            if (call.Object is null && args.Count == 2) return Equality(args[0], args[1], negated: false);
        }

        throw Unsupported(
            $"Method '{declaring?.Name}.{method.Name}' cannot be translated to SQL. Compute it before the query, or use a SqlFn function.",
            call.ToString());
    }

    private SqlExpr StringMethod(MethodCallExpression call)
    {
        var name = call.Method.Name;
        var args = call.Arguments;
        var target = call.Object;

        switch (name)
        {
            case nameof(string.Contains) when target is not null && args.Count == 1 && args[0].Type == typeof(string):
                return Like(target, args[0], prefix: true, suffix: true);
            case nameof(string.StartsWith) when target is not null && args.Count == 1 && args[0].Type == typeof(string):
                return Like(target, args[0], prefix: false, suffix: true);
            case nameof(string.EndsWith) when target is not null && args.Count == 1 && args[0].Type == typeof(string):
                return Like(target, args[0], prefix: true, suffix: false);
            case nameof(string.IsNullOrEmpty) when args.Count == 1:
            {
                var value = Value(args[0]);
                return new BinaryExpr(SqlBinaryOperator.Or, new IsNullExpr(value),
                    new BinaryExpr(SqlBinaryOperator.Equal, value, new ParameterExpr(SqlParameterValue.Of(""))));
            }
            case nameof(string.IsNullOrWhiteSpace) when args.Count == 1:
            {
                var value = Value(args[0]);
                // Blank: nothing left once tab, line feed, vertical tab, form feed, carriage return and spaces are taken
                // away (TRIM alone removes spaces only). Other Unicode white space counts as text.
                SqlExpr stripped = value;
                foreach (var c in "\t\n\v\f\r")
                    stripped = new FunctionExpr(SqlFunction.Replace, [stripped, new ParameterExpr(SqlParameterValue.Of(c.ToString())), new ParameterExpr(SqlParameterValue.Of(""))]);
                return new BinaryExpr(SqlBinaryOperator.Or, new IsNullExpr(value),
                    new BinaryExpr(SqlBinaryOperator.Equal, new FunctionExpr(SqlFunction.Trim, [stripped]), new ParameterExpr(SqlParameterValue.Of(""))));
            }
            case nameof(string.ToLower) or nameof(string.ToLowerInvariant) when target is not null && args.Count == 0:
                return Function(SqlFunction.Lower, target);
            case nameof(string.ToUpper) or nameof(string.ToUpperInvariant) when target is not null && args.Count == 0:
                return Function(SqlFunction.Upper, target);
            case nameof(string.Trim) when target is not null && args.Count == 0:
                return Function(SqlFunction.Trim, target);
            case nameof(string.TrimStart) when target is not null && args.Count == 0:
                return Function(SqlFunction.TrimStart, target);
            case nameof(string.TrimEnd) when target is not null && args.Count == 0:
                return Function(SqlFunction.TrimEnd, target);
            case nameof(string.IndexOf) when target is not null && args.Count == 1 && args[0].Type == typeof(string):
                return Function(SqlFunction.IndexOf, target, args[0]);
            case nameof(string.Replace) when target is not null && args.Count == 2 && args[0].Type == typeof(string):
                return Function(SqlFunction.Replace, target, args[0], args[1]);
            case nameof(string.Substring) when target is not null && args.Count is 1 or 2:
            {
                // SQL SUBSTRING is 1-based.
                var start = new BinaryExpr(SqlBinaryOperator.Add, Value(args[0]), new LiteralExpr(1));
                SqlExpr[] parts = args.Count == 2
                    ? [Value(target), start, Value(args[1])]
                    : [Value(target), start, new FunctionExpr(SqlFunction.Length, [Value(target)])];
                return new FunctionExpr(SqlFunction.Substring, parts);
            }
            case nameof(string.Concat) when target is null && args.All(a => a.Type == typeof(string)):
                return args.Select(a => ConcatOperand(Value(a))).Aggregate((l, r) => new BinaryExpr(SqlBinaryOperator.Concat, l, r));
            case nameof(string.Equals) when args.Count == 1 && target is not null:
                return Equality(target, args[0], negated: false);
            case nameof(string.Equals) when args.Count == 2 && target is null:
                return Equality(args[0], args[1], negated: false);
        }

        throw Unsupported($"String method '{name}' with these arguments cannot be translated to SQL.", call.ToString());
    }

    /// <summary>
    /// <c>col LIKE '%value%'</c>: a client value is escaped and bound; a column operand is escaped in SQL (nested
    /// <c>REPLACE</c>) before the wildcards are added, so a stored <c>%</c> or <c>_</c> matches literally, as in .NET.
    /// </summary>
    private SqlExpr Like(Expression target, Expression argument, bool prefix, bool suffix)
    {
        var operand = Value(target);
        if (!DependsOnParameters(argument))
        {
            var (value, root) = Evaluate(argument);
            Guard(root, IsStringFact, value);
            if (value is not string text)
                return new LiteralExpr(false);   // x.Contains(null) is never true
            var dialect = scope.Dialect;
            return new LikeExpr(operand, Slot(root, text,
                v => SqlParameterValue.Of((prefix ? "%" : "") + dialect.EscapeLike((string)v!) + (suffix ? "%" : ""))));
        }

        SqlExpr patternExpr = scope.Dialect.EscapeLike(Value(argument));
        if (prefix) patternExpr = new BinaryExpr(SqlBinaryOperator.Concat, new ParameterExpr(SqlParameterValue.Of("%")), patternExpr);
        if (suffix) patternExpr = new BinaryExpr(SqlBinaryOperator.Concat, patternExpr, new ParameterExpr(SqlParameterValue.Of("%")));
        return new LikeExpr(operand, patternExpr);
    }

    private SqlExpr MathMethod(MethodCallExpression call)
    {
        var args = call.Arguments;
        return call.Method.Name switch
        {
            nameof(Math.Abs) when args.Count == 1 => Function(SqlFunction.Abs, args[0]),
            nameof(Math.Floor) when args.Count == 1 => Function(SqlFunction.Floor, args[0]),
            nameof(Math.Ceiling) when args.Count == 1 => Function(SqlFunction.Ceiling, args[0]),
            nameof(Math.Round) => Round(call),
            nameof(Math.Min) when args.Count == 2 => Function(SqlFunction.Least, args[0], args[1]),
            nameof(Math.Max) when args.Count == 2 => Function(SqlFunction.Greatest, args[0], args[1]),
            _ => throw Unsupported($"Math method '{call.Method.Name}' with these arguments cannot be translated to SQL.", call.ToString()),
        };
    }

    private static readonly Func<object?, long> RoundingFact = static v => v is MidpointRounding mode ? (long)mode : -1;

    /// <summary>
    /// <c>Math.Round</c>: half-to-even like .NET unless <see cref="MidpointRounding.AwayFromZero"/> is given, which is what
    /// SQL <c>ROUND</c> does. Other modes have no SQL form.
    /// </summary>
    private SqlExpr Round(MethodCallExpression call)
    {
        var args = call.Arguments;
        Expression? digits = null, mode = null;
        switch (args.Count)
        {
            case 1: break;
            case 2 when args[1].Type == typeof(int): digits = args[1]; break;
            case 2 when args[1].Type == typeof(MidpointRounding): mode = args[1]; break;
            case 3 when args[1].Type == typeof(int) && args[2].Type == typeof(MidpointRounding): digits = args[1]; mode = args[2]; break;
            default: throw Unsupported("Math method 'Round' with these arguments cannot be translated to SQL.", call.ToString());
        }

        var awayFromZero = false;
        if (mode is not null)
        {
            if (DependsOnParameters(mode))
                throw Unsupported("The MidpointRounding mode of Math.Round cannot depend on the row.", call.ToString());
            var (value, root) = Evaluate(mode);
            Guard(root, RoundingFact, value);
            awayFromZero = value switch
            {
                MidpointRounding.AwayFromZero => true,
                MidpointRounding.ToEven => false,
                _ => throw Unsupported($"Math.Round with MidpointRounding.{value} cannot be translated to SQL; use ToEven or AwayFromZero.", call.ToString()),
            };
        }

        var x = Value(args[0]);
        var places = digits is null ? new LiteralExpr(0) : Value(digits);
        var round = RoundFunction(args[0]);
        SqlExpr Rounded(SqlExpr value) => new FunctionExpr(round, [value, places]);
        if (awayFromZero) return Rounded(x);

        // SQL ROUND rounds a midpoint away from zero (or as the platform likes, for floats). At a midpoint, and only there,
        // 2x has no digit left to round while x has; half of x is then never a midpoint, so rounding it and doubling
        // gives the even neighbour: 2.5 -> ROUND(1.25) * 2 = 2, 3.5 -> ROUND(1.75) * 2 = 4.
        var two = new LiteralExpr(2);
        var doubled = new BinaryExpr(SqlBinaryOperator.Multiply, x, two);
        var midpoint = new BinaryExpr(SqlBinaryOperator.And,
            new BinaryExpr(SqlBinaryOperator.Equal, Rounded(doubled), doubled),
            new BinaryExpr(SqlBinaryOperator.NotEqual, Rounded(x), x));
        var even = new BinaryExpr(SqlBinaryOperator.Multiply, Rounded(new BinaryExpr(SqlBinaryOperator.Divide, x, two)), two);
        return new CaseExpr([new CaseWhen(midpoint, even)], Rounded(x));
    }

    private static SqlFunction RoundFunction(Expression value) =>
        NonNullable(value.Type) is var type && (type == typeof(double) || type == typeof(float)) ? SqlFunction.RoundDouble : SqlFunction.Round;

    /// <summary><c>x.Col IN (@p0, @p1, ...)</c> from a client-side collection; long lists are split into OR'ed lists.</summary>
    private SqlExpr InList(Expression collection, Expression item)
    {
        collection = UnwrapSpanConversion(collection);
        if (DependsOnParameters(collection))
            throw Unsupported("Contains on a collection that depends on the row cannot be translated; use WhereIn with a subquery.");

        var context = ContextColumn(item);
        var operand = Value(item);
        var (shaped, root) = Evaluate(collection, RootKind.InValues);
        Guard(root, InShapeFact, shaped);
        var (values, hasNull) = (InValues)shaped!;

        // NULL never matches IN; test it separately so ids.Contains(x.ParentId) with a null entry still finds NULL rows.
        SqlExpr? result = null;
        var chunkSize = Math.Max(1, MaxInListValues);
        var dialect = scope.Dialect;
        // A very long list goes as one parameter (an array or a JSON document) where the database can read it back.
        if (values.Count > dialect.PackedListThreshold && PackedKind(values, context) is { } kind && dialect.PackedList(kind, false) is not null)
        {
            var list = Slot(root, shaped, v => dialect.PackList(kind, PackedValues(((InValues)v!).Values, context, kind)));
            result = new InListExpr(operand, [list]) { Packed = kind };
            return hasNull ? new BinaryExpr(SqlBinaryOperator.Or, result, new IsNullExpr(operand)) : result;
        }
        for (var start = 0; start < values.Count; start += chunkSize)
        {
            var items = new SqlExpr[Math.Min(chunkSize, values.Count - start)];
            for (var j = 0; j < items.Length; j++)
            {
                var index = start + j;
                items[j] = Slot(root, shaped, v => SqlParameterValue.ForColumn(((InValues)v!).Values[index], context));
            }
            SqlExpr list = new InListExpr(operand, items);
            result = result is null ? list : new BinaryExpr(SqlBinaryOperator.Or, result, list);
        }
        result ??= new InListExpr(operand, []);
        return hasNull ? new BinaryExpr(SqlBinaryOperator.Or, result, new IsNullExpr(operand)) : result;
    }

    private static PackedListKind? KindOf(object? stored) => stored switch
    {
        sbyte or byte or short or ushort or int or uint or long => PackedListKind.Integer,
        string => PackedListKind.Text,
        Guid => PackedListKind.Guid,
        _ => null,
    };

    /// <summary>The kind every value of the list has once it is in its stored form; null for other types and mixed lists.</summary>
    private static PackedListKind? PackedKind(List<object?> values, CL.Data.Mapping.ColumnMap? context)
    {
        PackedListKind? kind = null;
        foreach (var value in values)
        {
            var one = KindOf(SqlParameterValue.ForColumn(value, context).BoxedValue);
            if (one is null || (kind is not null && kind != one)) return null;
            kind = one;
        }
        return kind;
    }

    private static object[] PackedValues(List<object?> values, CL.Data.Mapping.ColumnMap? context, PackedListKind kind)
    {
        var packed = new object[values.Count];
        for (var i = 0; i < packed.Length; i++)
        {
            var stored = SqlParameterValue.ForColumn(values[i], context).BoxedValue;
            if (KindOf(stored) != kind) throw new InvalidOperationException($"A value of the Contains list is not {kind}; the list must hold values of one type.");
            packed[i] = kind == PackedListKind.Integer ? Convert.ToInt64(stored, System.Globalization.CultureInfo.InvariantCulture) : stored!;
        }
        return packed;
    }

    /// <summary>
    /// C# 14+ binds <c>array.Contains(x)</c> to <c>MemoryExtensions.Contains(ReadOnlySpan&lt;T&gt;, T)</c>, wrapping the
    /// array in an implicit span conversion that cannot be evaluated (a span cannot be boxed). Read the array instead.
    /// </summary>
    internal static Expression UnwrapSpanConversion(Expression expression)
    {
        while (true)
        {
            switch (expression)
            {
                case MethodCallExpression { Method.Name: "op_Implicit", Arguments.Count: 1 } call when IsSpan(call.Type):
                    expression = call.Arguments[0];
                    continue;
                case UnaryExpression { NodeType: ExpressionType.Convert } convert when IsSpan(convert.Type):
                    expression = convert.Operand;
                    continue;
                case NewExpression { Arguments.Count: 1 } ctor when IsSpan(ctor.Type):
                    expression = ctor.Arguments[0];
                    continue;
                default:
                    return expression;
            }
        }

        static bool IsSpan(Type type) => type.IsGenericType &&
            (type.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>) || type.GetGenericTypeDefinition() == typeof(Span<>));
    }

    private SqlExpr ArrayMethod(MethodCallExpression call)
    {
        if (!scope.Dialect.SupportsArrayFunctions)
            throw Unsupported("Native array functions are not supported by this provider.", call.ToString());
        var a = call.Arguments;
        return call.Method.Name switch
        {
            nameof(SqlFn.Array.Contains) => Function(SqlFunction.ArrayContains, a[0], a[1]),
            nameof(SqlFn.Array.ContainsAll) => Function(SqlFunction.ArrayContainsAll, a[0], a[1]),
            nameof(SqlFn.Array.ContainedBy) => Function(SqlFunction.ArrayContainedBy, a[0], a[1]),
            nameof(SqlFn.Array.Overlaps) => Function(SqlFunction.ArrayOverlaps, a[0], a[1]),
            nameof(SqlFn.Array.Length) => Function(SqlFunction.ArrayLength, a[0]),
            _ => throw Unsupported($"SqlFn.Array.{call.Method.Name} is not supported.", call.ToString()),
        };
    }

    private SqlExpr RangeMethod(MethodCallExpression call)
    {
        if (!scope.Dialect.SupportsRangeFunctions)
            throw Unsupported("Native range functions are not supported by this provider.", call.ToString());
        var a = call.Arguments;
        return call.Method.Name switch
        {
            nameof(SqlFn.Range.Contains) or nameof(SqlFn.Range.ContainsRange) => Function(SqlFunction.RangeContains, a[0], a[1]),
            nameof(SqlFn.Range.ContainedBy) => Function(SqlFunction.RangeContainedBy, a[0], a[1]),
            nameof(SqlFn.Range.Overlaps) => Function(SqlFunction.RangeOverlaps, a[0], a[1]),
            nameof(SqlFn.Range.Adjacent) => Function(SqlFunction.RangeAdjacent, a[0], a[1]),
            nameof(SqlFn.Range.IsEmpty) => Function(SqlFunction.RangeIsEmpty, a[0]),
            _ => throw Unsupported($"SqlFn.Range.{call.Method.Name} is not supported.", call.ToString()),
        };
    }

    private SqlExpr SqlFnMethod(MethodCallExpression call)
    {
        var a = call.Arguments;
        var json = call.Method.DeclaringType == typeof(SqlFn.Json);
        var fullText = call.Method.DeclaringType == typeof(SqlFn.FullText);
        return call.Method.Name switch
        {
            nameof(SqlFn.Json.Value) when json => Function(SqlFunction.JsonValue, a[0], a[1]),
            nameof(SqlFn.Json.Exists) when json => Function(SqlFunction.JsonExists, a[0], a[1]),
            nameof(SqlFn.Json.Contains) when json => Function(SqlFunction.JsonContains, a[0], a[1]),
            nameof(SqlFn.FullText.Match) when fullText => Function(SqlFunction.FullTextMatch, a[0], a[1]),
            nameof(SqlFn.Year) => Function(SqlFunction.Year, a[0]),
            nameof(SqlFn.Month) => Function(SqlFunction.Month, a[0]),
            nameof(SqlFn.Day) => Function(SqlFunction.Day, a[0]),
            nameof(SqlFn.Hour) => Function(SqlFunction.Hour, a[0]),
            nameof(SqlFn.Minute) => Function(SqlFunction.Minute, a[0]),
            nameof(SqlFn.DayOfWeek) => Function(SqlFunction.DayOfWeek, a[0]),
            nameof(SqlFn.Date) => AsReturned(call, Function(SqlFunction.Date, a[0])),
            nameof(SqlFn.BucketUtc) => AsReturned(call, Function(SqlFunction.BucketUtc, a[0], a[1])),
            nameof(SqlFn.UtcNow) => new FunctionExpr(SqlFunction.UtcNow, []),
            nameof(SqlFn.Coalesce) => new FunctionExpr(SqlFunction.Coalesce, Expand(a[0])),
            nameof(SqlFn.IfNull) => Function(SqlFunction.Coalesce, a[0], a[1]),
            nameof(SqlFn.Least) => new FunctionExpr(SqlFunction.Least, OrderedArguments(a[0])),
            nameof(SqlFn.Greatest) => new FunctionExpr(SqlFunction.Greatest, OrderedArguments(a[0])),
            nameof(SqlFn.Lower) => Function(SqlFunction.Lower, a[0]),
            nameof(SqlFn.Upper) => Function(SqlFunction.Upper, a[0]),
            nameof(SqlFn.Trim) => Function(SqlFunction.Trim, a[0]),
            nameof(SqlFn.Length) => Function(SqlFunction.Length, a[0]),
            nameof(SqlFn.Concat) => Expand(a[0]).Aggregate((l, r) => new BinaryExpr(SqlBinaryOperator.Concat, l, r)),
            nameof(SqlFn.Like) => new LikeExpr(Value(a[0]), Value(a[1])),
            nameof(SqlFn.Round) => Function(RoundFunction(a[0]), a[0], a[1]),
            nameof(SqlFn.Floor) => Function(SqlFunction.Floor, a[0]),
            nameof(SqlFn.Ceiling) => Function(SqlFunction.Ceiling, a[0]),
            nameof(SqlFn.Abs) => Function(SqlFunction.Abs, a[0]),
            _ => throw Unsupported($"SqlFn.{call.Method.Name} is not supported.", call.ToString()),
        };
    }

    /// <summary>A date/time function's result in the form of the value the call returns (DateTimeOffset or DateTime).</summary>
    private static SqlExpr AsReturned(MethodCallExpression call, SqlExpr value) =>
        call.Type == typeof(DateTimeOffset) ? new FunctionExpr(SqlFunction.UtcOffset, [value]) : value;

    /// <summary>The arguments of <c>Least</c> and <c>Greatest</c>, compared by the order of the first one.</summary>
    private SqlExpr[] OrderedArguments(Expression array)
    {
        var arguments = Expand(array);
        if (arguments.Length > 0 && array.Type.GetElementType() is { } element)
            arguments[0] = SqlTranslator.Ordered(arguments[0], element, scope.Dialect);
        return arguments;
    }

    /// <summary>Arguments of a <c>params</c> array: each element when written inline, else the evaluated array's items.</summary>
    private SqlExpr[] Expand(Expression array)
    {
        if (array is NewArrayExpression { NodeType: ExpressionType.NewArrayInit } inline)
            return inline.Expressions.Select(e => Value(e)).ToArray();
        if (DependsOnParameters(array))
            throw Unsupported("A params array built from row values must be written inline.", array.ToString());
        var (shaped, root) = Evaluate(array, RootKind.List);
        Guard(root, NullPatternFact, shaped);
        var items = (List<object?>)shaped!;
        var result = new SqlExpr[items.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var index = i;
            result[i] = items[i] is null
                ? NullExpr.Instance
                : Slot(root, shaped, v => SqlParameterValue.ForColumn(((List<object?>)v!)[index], null));
        }
        return result;
    }

    private static TranslationException Unsupported(string message, string details) => new(message, details);
}
