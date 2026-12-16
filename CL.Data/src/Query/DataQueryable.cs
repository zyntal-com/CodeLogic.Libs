using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Sql;
using CL.Data.Translation;
using CL.Data.Writes;
using CodeLogic.Core.Results;

namespace CL.Data.Query;

/// <summary>Asynchronous execution of standard LINQ expressions through CL.Data.</summary>
public static class DataQueryable
{
    /// <summary>Materializes a CL.Data IQueryable using parameterized SQL on the configured provider.</summary>
    /// <param name="source">Deferred CL.Data query, including any terminal projection.</param>
    /// <param name="ct">Token used to cancel database work.</param>
    /// <returns>Materialized rows or the translation, routing or database error returned by the query.</returns>
    public static ValueTask<Result<List<T>>> ToDataListAsync<T>(this IQueryable<T> source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Provider is IDataLinqProvider provider ? provider.ListAsync<T>(source.Expression, ct)
            : new(DataErrors.Unsupported("The query does not use a CL.Data provider."));
    }
}

/// <summary>Exposes query planning and asynchronous materialization to composable CL.Data query roots.</summary>
internal interface IDataLinqProvider : IQueryProvider
{
    /// <summary>Database view whose tenant, filters and routing apply to this query.</summary>
    Database Database { get; }
    /// <summary>Translates an entity query to a select statement and its mapped result shape.</summary>
    Result<(SelectStatement Select, EntityMap Map, string Table)> Plan(Expression expression);
    /// <summary>Executes the planned query and materializes its entity or projected rows.</summary>
    ValueTask<Result<List<T>>> ListAsync<T>(Expression expression, CancellationToken ct);
}

/// <summary>Holds a deferred expression and delegates execution to its originating database view.</summary>
internal sealed class DataLinqQuery<T>(IDataLinqProvider provider, Expression? expression = null) : IOrderedQueryable<T>
{
    /// <inheritdoc />
    public Type ElementType => typeof(T);
    /// <inheritdoc />
    public Expression Expression => expression ?? Expression.Constant(this);
    /// <inheritdoc />
    public IQueryProvider Provider => provider;
    /// <summary>Materializes the query for synchronous LINQ enumeration and throws on a failed result.</summary>
    public IEnumerator<T> GetEnumerator() => provider.ListAsync<T>(Expression, default).AsTask().GetAwaiter().GetResult().ValueOrThrow().GetEnumerator();
    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Translates standard query operators for the mapped root into CL.Data's SQL tree.</summary>
internal sealed class DataLinqProvider<TRoot>(Database database) : IDataLinqProvider
{
    /// <inheritdoc />
    public Database Database => database;
    /// <inheritdoc />
    public IQueryable<T> CreateQuery<T>(Expression expression) => new DataLinqQuery<T>(this, expression);
    /// <inheritdoc />
    public IQueryable CreateQuery(Expression expression) => expression.Type == typeof(IQueryable<TRoot>)
        ? CreateQuery<TRoot>(expression) : throw new NotSupportedException("Use generic CreateQuery<T> for projections.");
    /// <summary>Scalar execution through IQueryProvider is unsupported. Use the async list terminal or the typed query builder.</summary>
    public object? Execute(Expression expression) => throw new NotSupportedException("Materialize the CL.Data query with ToDataListAsync.");
    /// <summary>Scalar execution through IQueryProvider is unsupported. Use the async list terminal or the typed query builder.</summary>
    public T Execute<T>(Expression expression) => throw new NotSupportedException("Materialize the CL.Data query with ToDataListAsync.");

    /// <summary>Extracts the quoted lambda supplied by a standard Queryable operator.</summary>
    private static LambdaExpression? Lambda(Expression argument) =>
        argument is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression lambda } ? lambda : null;

    /// <inheritdoc />
    public Result<(SelectStatement Select, EntityMap Map, string Table)> Plan(Expression expression)
    {
        if (expression is ConstantExpression { Value: IQueryable root } && ReferenceEquals(root.Provider, this))
        {
            var initial = database.Query<TRoot>().PlanSelect();
            if (initial.IsFailure) return initial.Error!;
            return (initial.Value.Select, initial.Value.Accessor.Map, initial.Value.Table);
        }
        if (expression is not MethodCallExpression call || call.Method.DeclaringType != typeof(Queryable) || call.Arguments.Count < 2)
            return Unsupported(expression);
        var source = Plan(call.Arguments[0]);
        if (source.IsFailure) return source.Error!;
        var (select, map, table) = source.Value;
        var method = call.Method.Name;
        if (method is nameof(Queryable.Union) or nameof(Queryable.Concat) or nameof(Queryable.Intersect) or nameof(Queryable.Except))
        {
            if (call.Arguments.Count != 2 || RootProvider(call.Arguments[1]) is not { } rhs || !ReferenceEquals(rhs.Database, database))
                return Unsupported(expression);
            var right = rhs.Plan(call.Arguments[1]);
            if (right.IsFailure) return right.Error!;
            if (right.Value.Map != map) return Unsupported(expression);
            var op = method switch { nameof(Queryable.Union) => "UNION", nameof(Queryable.Concat) => "UNION ALL",
                nameof(Queryable.Intersect) => "INTERSECT", _ => "EXCEPT" };
            var set = new TableRef(table, Alias: "combined")
            {
                Subquery = new SelectStatement(Source(select, "a")),
                SetOperation = (op, new SelectStatement(Source(right.Value.Select, "b")))
            };
            return (new SelectStatement(set), map, table);
        }
        if (select.Limit is not null || select.Offset is not null)
            select = new SelectStatement(new TableRef(table, Alias: "page") { Subquery = select }) { OrderBy = select.OrderBy };
        if (method is nameof(Queryable.Skip) or nameof(Queryable.Take) && call.Arguments[1] is ConstantExpression { Value: int count })
        {
            var value = new ParameterExpr(SqlParameterValue.Of((long)Math.Max(0, count)));
            // SQL Server rejects FETCH NEXT 0. An empty predicate has the same semantics on every provider.
            if (method == nameof(Queryable.Take) && count <= 0) select = select with { Where = new LiteralExpr(false) };
            else select = method == nameof(Queryable.Skip) ? select with { Offset = value } : select with { Limit = value };
            return (select, map, table);
        }
        if (call.Arguments.Count != 2 || Lambda(call.Arguments[1]) is not { Parameters.Count: 1 } lambda || lambda.Parameters[0].Type != typeof(TRoot))
            return Unsupported(expression);
        var scope = new TranslationScope(database.Provider.Dialect, database.NamingPolicy).Bind(lambda.Parameters[0], map);
        if (method == nameof(Queryable.Where))
        {
            if (lambda.Body is MethodCallExpression any && any.Method.Name == nameof(Queryable.Any) &&
                (any.Method.DeclaringType == typeof(Queryable) || any.Method.DeclaringType == typeof(Enumerable)))
            {
                // A navigation predicate must be written inline: a captured Func is a compiled delegate, not an expression.
                LambdaExpression? predicate = null;
                if (any.Arguments.Count == 2 && (predicate = any.Arguments[1] as LambdaExpression ?? Lambda(any.Arguments[1])) is null) return Unsupported(any);
                var exists = any.Method.DeclaringType == typeof(Enumerable) &&
                    any.Arguments[0] is MemberExpression navigation && navigation.Expression == lambda.Parameters[0] &&
                    NavigationMapping.Collections.TryGetValue((typeof(TRoot), navigation.Member.Name), out var mapping)
                    ? mapping(database, map, predicate, lambda.Parameters[0])
                    : CorrelatedAny(any, lambda.Parameters[0], map);
                if (exists.IsFailure) return exists.Error!;
                return (new SelectStatement(Source(select, "outer_row")) { Where = exists.Value, OrderBy = select.OrderBy }, map, table);
            }
            var condition = SqlTranslator.TranslatePredicate(lambda, scope);
            if (condition.IsFailure) return condition.Error!;
            return (select with { Where = ReadPlanner.And(select.Where, condition.Value) }, map, table);
        }
        if (method is nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending) or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending))
        {
            var key = SqlTranslator.TranslateOrdered(lambda, scope);
            if (key.IsFailure) return key.Error!;
            var order = new OrderItem(key.Value!, method.EndsWith("Descending", StringComparison.Ordinal));
            select = select with { OrderBy = method.StartsWith("Then", StringComparison.Ordinal) ? [.. select.OrderBy, order] : [order] };
            return (select, map, table);
        }
        return Unsupported(expression);
    }

    /// <summary>Correlates a captured query with the outer entity and builds an EXISTS predicate.</summary>
    private Result<SqlExpr> CorrelatedAny(MethodCallExpression any, ParameterExpression outer, EntityMap outerMap)
    {
        // A captured query is data. Read closure fields only, never invoke user properties or methods to discover a source.
        if (CapturedField(any.Arguments[0]) is not IQueryable { Provider: IDataLinqProvider provider } query ||
            !ReferenceEquals(provider.Database, database)) return Unsupported(any);
        var inner = provider.Plan(query.Expression);
        if (inner.IsFailure) return inner.Error!;
        SqlExpr? predicate = null;
        if (any.Arguments.Count == 2)
        {
            if (Lambda(any.Arguments[1]) is not { Parameters.Count: 1 } lambda) return Unsupported(any);
            var scope = new TranslationScope(database.Provider.Dialect, database.NamingPolicy)
                .Bind(outer, outerMap, "outer_row").Bind(lambda.Parameters[0], inner.Value.Map, "inner_row");
            var translated = SqlTranslator.TranslatePredicate(lambda, scope);
            if (translated.IsFailure) return translated.Error!;
            predicate = translated.Value;
        }
        return new ExistsExpr(new SelectStatement(Source(inner.Value.Select, "inner_row"))
            { Projection = [new(new LiteralExpr(1))], Where = predicate });
    }

    /// <summary>Reads a captured field chain without invoking application getters or methods.</summary>
    private static object? CapturedField(Expression? expression) => expression switch
    {
        ConstantExpression value => value.Value,
        MemberExpression { Member: FieldInfo field } member when CapturedField(member.Expression) is { } owner => field.GetValue(owner),
        _ => null
    };

    /// <inheritdoc />
    public async ValueTask<Result<List<T>>> ListAsync<T>(Expression expression, CancellationToken ct)
    {
        if (expression is MethodCallExpression call && call.Method.DeclaringType == typeof(Queryable))
        {
            if (call.Method.Name == nameof(Queryable.Join)) return await JoinAsync<T>(call, ct).ConfigureAwait(false);
            if (call.Method.Name == nameof(Queryable.Select) && Lambda(call.Arguments[1]) is { Parameters.Count: 1 } selector)
            {
                var input = Plan(call.Arguments[0]);
                if (input.IsFailure) return input.Error!;
                var (select, map, table) = input.Value;
                var scope = new TranslationScope(database.Provider.Dialect, database.NamingPolicy).Bind(selector.Parameters[0], map);
                return await ProjectAsync<T>(selector, scope, select, table, DataTags.TableOnly(table), ct).ConfigureAwait(false);
            }
        }
        var plan = Plan(expression);
        if (plan.IsFailure) return plan.Error!;
        if (typeof(T) != typeof(TRoot)) return Unsupported(expression);
        var accessor = EntityAccessorRegistry.Get<T>();
        if (accessor.IsFailure) return accessor.Error!;
        return await database.QueryAsync(plan.Value.Select, accessor.Value, plan.Value.Table, DataTags.TableOnly(plan.Value.Table), ct).ConfigureAwait(false);
    }

    /// <summary>Translates both sides of an inner join and materializes the result selector.</summary>
    private async ValueTask<Result<List<T>>> JoinAsync<T>(MethodCallExpression call, CancellationToken ct)
    {
        if (call.Arguments.Count != 5 || Lambda(call.Arguments[2]) is not { } leftKey || Lambda(call.Arguments[3]) is not { } rightKey ||
            Lambda(call.Arguments[4]) is not { } selector) return Unsupported(call);
        if (RootProvider(call.Arguments[1]) is not { } other || !ReferenceEquals(other.Database, database))
            return DataErrors.TranslationFailed("Joined queries must use the same CL.Data database view.");
        var left = Plan(call.Arguments[0]);
        if (left.IsFailure) return left.Error!;
        var right = other.Plan(call.Arguments[1]);
        if (right.IsFailure) return right.Error!;
        var scope = new TranslationScope(database.Provider.Dialect, database.NamingPolicy)
            .Bind(leftKey.Parameters[0], left.Value.Map, "l").Bind(rightKey.Parameters[0], right.Value.Map, "r");
        var a = SqlTranslator.TranslateValue(leftKey, scope);
        if (a.IsFailure) return a.Error!;
        var b = SqlTranslator.TranslateValue(rightKey, scope);
        if (b.IsFailure) return b.Error!;
        var select = new SelectStatement(Source(left.Value.Select, "l"))
        {
            Joins = [new(SqlJoinKind.Inner, Source(right.Value.Select, "r"), new BinaryExpr(SqlBinaryOperator.Equal, a.Value!, b.Value!))],
            // Like LINQ to Objects: the outer sequence's order first, then the inner one's within equal outer rows.
            OrderBy = [.. Qualify(left.Value.Select.OrderBy, "l"), .. Qualify(right.Value.Select.OrderBy, "r")],
        };
        scope.Bind(selector.Parameters[0], left.Value.Map, "l").Bind(selector.Parameters[1], right.Value.Map, "r");
        return await ProjectAsync<T>(selector, scope, select, left.Value.Table, [left.Value.Table, right.Value.Table], ct).ConfigureAwait(false);
    }

    /// <summary>Re-targets a side's sort keys at its derived-table alias in the joined select.</summary>
    private static IEnumerable<OrderItem> Qualify(IReadOnlyList<OrderItem> order, string alias) =>
        order.Select(o => o with { Expression = SqlDialect.QualifyColumns(o.Expression, alias) });

    /// <summary>Wraps a select as a derived table, retaining inner ordering when paging requires it.</summary>
    private static TableRef Source(SelectStatement query, string alias) => new(query.From.Name, Alias: alias)
        { Subquery = query.Offset is null && query.Limit is null ? query with { OrderBy = [] } : query };

    /// <summary>Follows the source of a query expression to its originating CL.Data provider.</summary>
    private static IDataLinqProvider? RootProvider(Expression expression)
    {
        while (expression is MethodCallExpression call && call.Method.DeclaringType == typeof(Queryable)) expression = call.Arguments[0];
        return expression is ConstantExpression { Value: IQueryable root } ? root.Provider as IDataLinqProvider : null;
    }

    /// <summary>Builds the projected columns and reader, then executes them against the database view.</summary>
    private async ValueTask<Result<List<T>>> ProjectAsync<T>(LambdaExpression selector, TranslationScope scope, SelectStatement select,
        string table, IReadOnlyList<string> tags, CancellationToken ct)
    {
        var projection = ProjectionPlan<T>.Create(selector, scope);
        if (projection.IsFailure) return projection.Error!;
        return await database.QueryProjectedAsync(select with { Projection = projection.Value!.Columns }, projection.Value.Materialize, table, tags, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Identifies the operator or source whose expression shape could not be translated.</summary>
    private static Error Unsupported(Expression expression) => DataErrors.TranslationFailed(
        expression is MethodCallExpression call ? $"Queryable operator '{call.Method.Name}' is unsupported in this position." : "Unsupported query source.");
}
