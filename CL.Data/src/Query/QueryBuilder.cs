using System.Linq.Expressions;
using System.Numerics;
using CL.Data.Caching;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Sql;
using CL.Data.Translation;
using CL.Data.Writes;
using CodeLogic.Core.Results;

namespace CL.Data.Query;

/// <summary>
/// A typed query over <typeparamref name="T"/>. Builder methods return a new query (the original is unchanged, so a
/// query can be reused); lambdas are translated when a terminal method runs, and an untranslatable lambda fails that
/// call with <c>data.translation_failed</c>. Soft-deleted rows and other tenants' rows are filtered out.
/// </summary>
/// <example>
/// <code>
/// var top = await db.Query&lt;Order&gt;()
///     .Where(o =&gt; o.Total &gt; 100 &amp;&amp; o.Status == Status.Paid)
///     .OrderByDescending(o =&gt; o.Total).ThenBy(o =&gt; o.Id)
///     .Take(20)
///     .ToListAsync(ct);
/// </code>
/// </example>
public sealed class QueryBuilder<T>
{
    private const string Alias = "t0";

    private readonly Database _db;
    private readonly QueryState _state;

    internal QueryBuilder(Database db) : this(db, QueryState.Empty) { }

    private QueryBuilder(Database db, QueryState state)
    {
        _db = db;
        _state = state;
    }

    private QueryBuilder<T> With(QueryState state) => new(_db, state);

    // ── Building ────────────────────────────────────────────────────────────

    /// <summary>Adds a condition (several are combined with AND).</summary>
    public QueryBuilder<T> Where(Expression<Func<T, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return With(_state with { Filters = [.. _state.Filters, new Filter(predicate, null, false)] });
    }

    /// <summary>
    /// Keeps rows for which a <typeparamref name="TInner"/> row matching <paramref name="correlation"/> exists (correlated
    /// <c>EXISTS</c>); the inner entity's own filters (soft delete, tenant) apply.
    /// </summary>
    public QueryBuilder<T> WhereExists<TInner>(Expression<Func<T, TInner, bool>> correlation)
    {
        ArgumentNullException.ThrowIfNull(correlation);
        InnerMaps.Ensure<TInner>();
        return With(_state with { Filters = [.. _state.Filters, new Filter(correlation, typeof(TInner), false)], Correlated = true });
    }

    /// <summary>Keeps rows for which no matching <typeparamref name="TInner"/> row exists (<c>NOT EXISTS</c>).</summary>
    public QueryBuilder<T> WhereNotExists<TInner>(Expression<Func<T, TInner, bool>> correlation)
    {
        ArgumentNullException.ThrowIfNull(correlation);
        InnerMaps.Ensure<TInner>();
        return With(_state with { Filters = [.. _state.Filters, new Filter(correlation, typeof(TInner), true)], Correlated = true });
    }

    /// <summary>
    /// Keeps rows whose <paramref name="key"/> is among the <paramref name="innerKey"/> values of <typeparamref name="TInner"/>
    /// rows matching <paramref name="innerFilter"/> (<c>IN (SELECT ...)</c>).
    /// </summary>
    public QueryBuilder<T> WhereIn<TInner, TKey>(Expression<Func<T, TKey>> key, Expression<Func<TInner, TKey>> innerKey,
        Expression<Func<TInner, bool>>? innerFilter = null)
    {
        InnerMaps.Ensure<TInner>();
        return With(_state with { Subqueries = [.. _state.Subqueries, new SubqueryFilter(key, typeof(TInner), innerKey, innerFilter, false)], Correlated = true });
    }

    /// <summary>Keeps rows whose <paramref name="key"/> is not among the <paramref name="innerKey"/> values (<c>NOT IN (SELECT ...)</c>).</summary>
    public QueryBuilder<T> WhereNotIn<TInner, TKey>(Expression<Func<T, TKey>> key, Expression<Func<TInner, TKey>> innerKey,
        Expression<Func<TInner, bool>>? innerFilter = null)
    {
        InnerMaps.Ensure<TInner>();
        return With(_state with { Subqueries = [.. _state.Subqueries, new SubqueryFilter(key, typeof(TInner), innerKey, innerFilter, true)], Correlated = true });
    }

    /// <summary>
    /// Locks the selected rows until the transaction ends (<c>FOR UPDATE</c>; table hints on SQL Server; SQLite
    /// transactions already hold the write lock). Needs a transaction.
    /// </summary>
    public QueryBuilder<T> ForUpdate(LockWait wait = LockWait.Wait) => With(_state with { Lock = new LockClause(LockMode.Update, wait) });

    /// <summary>Takes a shared lock on the selected rows until the transaction ends. Needs a transaction.</summary>
    public QueryBuilder<T> ForShare(LockWait wait = LockWait.Wait) => With(_state with { Lock = new LockClause(LockMode.Share, wait) });

    /// <summary>
    /// States that a set-based <see cref="UpdateAsync"/>, <see cref="UpdateAndGetAsync"/> or <see cref="DeleteAsync"/>
    /// without a filter is meant to change every row (of the tenant). Without it such a write is refused with
    /// <c>data.validation</c>: a missing <c>Where</c> is far more often a bug than an intention.
    /// </summary>
    public QueryBuilder<T> AllRows() => With(_state with { AllRows = true });

    // A set-based write with no filter of the caller's (tenant, soft-delete and global filters do not count).
    private Error? UnfilteredWrite(string operation, bool limited = false) =>
        _state.AllRows || limited || _state.Filters.Count > 0 || _state.Subqueries.Count > 0
            ? null
            : DataErrors.Validation($"A set-based {operation} without Where would change every row. Add a filter, or call AllRows() when that is intended.");

    /// <summary>Also returns soft-deleted rows.</summary>
    public QueryBuilder<T> IncludeDeleted() => With(_state with { IncludeDeleted = true });

    /// <summary>
    /// Reads without tracking. A query from <see cref="DataUnitOfWork.Query{T}"/> tracks the entities it returns; after
    /// this call it returns detached copies that the unit of work does not save. Other queries are not tracked anyway.
    /// </summary>
    public QueryBuilder<T> AsNoTracking() => _state.Tracker is null ? this : With(_state with { Tracker = null });

    /// <summary>True when the entities this query returns are tracked by a unit of work.</summary>
    public bool IsTracking => _state.Tracker is not null;

    /// <summary>The unit of work that tracks this query's entities, or null.</summary>
    internal DataUnitOfWork? Tracker => _state.Tracker;

    /// <summary>This query, tracked by <paramref name="work"/>.</summary>
    internal QueryBuilder<T> TrackedBy(DataUnitOfWork work) => With(_state with { Tracker = work });

    /// <summary>Routes this query's reads by <paramref name="preference"/> (for example <c>ReadPreference.Primary</c> for fresh data).</summary>
    public QueryBuilder<T> ReadFrom(CL.Data.Routing.ReadPreference preference) => new(_db.ReadFrom(preference), _state);

    /// <summary>
    /// Serves this query from the result cache (<c>DatabaseOptions.Cache</c>) when possible. Writes through CL.Data to any
    /// table the query reads drop the cached result. Projections, groups and joins built from this query are cached too.
    /// </summary>
    public QueryBuilder<T> WithCache(CachePolicy? policy = null) => With(_state with { Cache = policy ?? CachePolicy.Default });

    /// <summary>Serves this query from the result cache for <paramref name="ttl"/>.</summary>
    public QueryBuilder<T> WithCache(TimeSpan ttl) => WithCache(CachePolicy.For(ttl));

    /// <summary>The cache policy of this query (null: not cached).</summary>
    internal CachePolicy? CachePolicy => _state.Cache;

    /// <summary>
    /// Leaves out the user filters (<c>DatabaseOptions.Filters</c>) for this query: all of them, or the ones named. Soft delete
    /// is lifted with <see cref="IncludeDeleted"/>; the tenant filter always applies.
    /// </summary>
    public QueryBuilder<T> IgnoreFilters(params string[] names) =>
        With(_state with { Ignore = names.Length == 0 ? FilterSelection.All : new FilterSelection(false, names) });

    /// <summary>Sorts by <paramref name="key"/> ascending (replacing earlier sorts).</summary>
    public QueryBuilder<T> OrderBy<TKey>(Expression<Func<T, TKey>> key) => With(_state with { Order = [new Sort(key, false)] });

    /// <summary>Sorts by <paramref name="key"/> descending (replacing earlier sorts).</summary>
    public QueryBuilder<T> OrderByDescending<TKey>(Expression<Func<T, TKey>> key) => With(_state with { Order = [new Sort(key, true)] });

    /// <summary>Adds a secondary ascending sort.</summary>
    public QueryBuilder<T> ThenBy<TKey>(Expression<Func<T, TKey>> key) => With(_state with { Order = [.. _state.Order, new Sort(key, false)] });

    /// <summary>Adds a secondary descending sort.</summary>
    public QueryBuilder<T> ThenByDescending<TKey>(Expression<Func<T, TKey>> key) => With(_state with { Order = [.. _state.Order, new Sort(key, true)] });

    /// <summary>
    /// Returns at most <paramref name="count"/> rows. Take and Skip page this query's own rows: a join, a group or an
    /// aggregate (other than <see cref="CountAsync"/>, which ignores them) built on a paged query fails with
    /// <c>data.validation</c>; page the joined or grouped query instead.
    /// </summary>
    public QueryBuilder<T> Take(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return With(_state with { Take = count });
    }

    /// <summary>Skips <paramref name="count"/> rows (an order makes this stable; the key is used when none is given).</summary>
    public QueryBuilder<T> Skip(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return With(_state with { Skip = count });
    }

    /// <summary>Leaves these properties out of the SELECT (they keep their default values). Key columns cannot be excluded.</summary>
    public QueryBuilder<T> Exclude(params ReadOnlySpan<Expression<Func<T, object?>>> properties)
    {
        List<LambdaExpression> excluded = [.. _state.Excluded];
        foreach (var property in properties) excluded.Add(property);
        return With(_state with { Excluded = excluded });
    }

    /// <summary>Groups rows by <paramref name="key"/> (a value, or an anonymous type for several columns).</summary>
    public GroupedQuery<T, TKey> GroupBy<TKey>(Expression<Func<T, TKey>> key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return new GroupedQuery<T, TKey>(this, key);
    }

    /// <summary>Projects each row with <paramref name="selector"/> (computed values allowed).</summary>
    public ProjectedQuery<T, TResult> Select<TResult>(Expression<Func<T, TResult>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return new ProjectedQuery<T, TResult>(this, selector);
    }

    internal Database Database => _db;

    /// <summary>Loads the declared relationship after applying this query's filters, ordering and paging.</summary>
    /// <param name="relationship">Collection, reference or link-table descriptor used to load the first level.</param>
    /// <returns>A deferred include query with a per-execution identity map shared by subsequent levels.</returns>
    public IncludedQuery<T, TChild> Include<TChild>(EntityRelationship<T, TChild> relationship)
    {
        ArgumentNullException.ThrowIfNull(relationship);
        return new IncludedQuery<T, T>(Database, _state.Tracker, async (identities, ct) =>
        {
            var roots = await ToListAsync(ct).ConfigureAwait(false);
            if (roots.IsFailure) return roots.Error!;
            var accessor = EntityAccessorRegistry.Get<T>();
            if (accessor.IsFailure) return accessor.Error!;
            var rows = roots.Value!.Select(row => identities.Resolve(row, accessor.Value!)).ToList();
            return (rows, rows);
        }).ThenInclude(relationship);
    }

    /// <summary>Limits a projected first-row read while preserving an empty source.</summary>
    internal QueryBuilder<T> FirstRow() => _state.Take == 0 ? this : Take(1);

    /// <summary>True when Take or Skip limit this query's rows.</summary>
    internal bool HasOrder => _state.Order.Count > 0;

    internal bool HasPaging => _state.Take is not null || _state.Skip is > 0;

    internal Result<(SelectStatement Select, IEntityAccessor<T> Accessor, string Table)> PlanSelect() => BuildSelect();

    /// <summary>The statement a terminal runs (compiled queries plan it once and replay it).</summary>
    internal Result<(SelectStatement Select, IEntityAccessor<T> Accessor, string Table)> PlanTerminal(CompiledTerminal terminal)
    {
        switch (terminal)
        {
            case CompiledTerminal.List:
                return BuildSelect();
            case CompiledTerminal.First:
                return BuildSelect(takeOverride: 1);
            case CompiledTerminal.Count:
            {
                var plan = BuildSelect(ignorePaging: true);
                if (plan.IsFailure) return plan;
                var (select, accessor, table) = plan.Value!;
                return (select with { Projection = [new ProjectionItem(new AggregateExpr(SqlAggregate.LongCount, null))], OrderBy = [] }, accessor, table);
            }
            case CompiledTerminal.Any:
            {
                return PlanAny();
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(terminal), terminal, null);
        }
    }

    internal TranslationScope ScopeFor(EntityMap map, ParameterExpression parameter) => Scope(map, parameter);

    // ── Joins ───────────────────────────────────────────────────────────────

    /// <summary>Inner-joins <typeparamref name="T2"/> on <paramref name="on"/>; this query's conditions apply to the first table.</summary>
    public JoinedQuery<T, T2> Join<T2>(Expression<Func<T, T2, bool>> on)
    {
        ArgumentNullException.ThrowIfNull(on);
        InnerMaps.Ensure<T2>();
        return new JoinedQuery<T, T2>(JoinCore.Start(_db, JoinSource(), _state.Cache, _state.Tracker).Join(typeof(T2), SqlJoinKind.Inner, on));
    }

    /// <summary>Left-joins <typeparamref name="T2"/> on <paramref name="on"/> (the joined entity is null when nothing matched).</summary>
    public JoinedQuery<T, T2> LeftJoin<T2>(Expression<Func<T, T2, bool>> on)
    {
        ArgumentNullException.ThrowIfNull(on);
        InnerMaps.Ensure<T2>();
        return new JoinedQuery<T, T2>(JoinCore.Start(_db, JoinSource(), _state.Cache, _state.Tracker).Join(typeof(T2), SqlJoinKind.Left, on));
    }

    /// <summary>
    /// Inner-joins <typeparamref name="T2"/> where <paramref name="leftKey"/> equals <paramref name="rightKey"/>. Composite keys
    /// use anonymous types with matching members: <c>Join&lt;Line, object&gt;(o =&gt; new { o.Id, o.Shop }, l =&gt; new { Id = l.OrderId, l.Shop })</c>.
    /// </summary>
    public JoinedQuery<T, T2> Join<T2, TKey>(Expression<Func<T, TKey>> leftKey, Expression<Func<T2, TKey>> rightKey) =>
        Join(KeyJoin(leftKey, rightKey));

    private static Expression<Func<T, T2, bool>> KeyJoin<T2, TKey>(Expression<Func<T, TKey>> leftKey, Expression<Func<T2, TKey>> rightKey)
    {
        var left = leftKey.Body;
        var right = rightKey.Body;
        Expression body;
        if (left is NewExpression l && right is NewExpression r && l.Arguments.Count == r.Arguments.Count)
        {
            body = l.Arguments.Zip(r.Arguments, (a, b) => (Expression)Expression.Equal(a, b))
                .Aggregate(Expression.AndAlso);
        }
        else
        {
            body = Expression.Equal(left, right);
        }
        return Expression.Lambda<Func<T, T2, bool>>(body, leftKey.Parameters[0], rightKey.Parameters[0]);
    }

    private Func<Result<(SelectStatement, EntityMap)>> JoinSource()
    {
        var source = With(_state with { Correlated = true });
        return () =>
        {
            // A join has one FROM table, so the source cannot be limited before it is joined; say so instead of joining every row.
            if (source.HasPaging)
                return Result<(SelectStatement, EntityMap)>.Failure(DataErrors.Validation(
                    "Take and Skip on the source query of a join are not supported: page the joined query (Join(...).Take(n)), or filter the source with Where."));
            var plan = source.BuildSelect(ignorePaging: true);
            return plan.IsFailure
                ? Result<(SelectStatement, EntityMap)>.Failure(plan.Error!)
                : Result<(SelectStatement, EntityMap)>.Success((plan.Value!.Select, plan.Value.Accessor.Map));
        };
    }

    // ── Reading ─────────────────────────────────────────────────────────────

    /// <summary>Runs the query and returns every row.</summary>
    public async ValueTask<Result<List<T>>> ToListAsync(CancellationToken ct = default)
    {
        if (_state.Tracker is not { } tracker) return await ReadListAsync(ct).ConfigureAwait(false);
        if (tracker.Ready() is { IsFailure: true } notReady) return notReady.Error!;
        var rows = await ReadListAsync(ct).ConfigureAwait(false);
        return rows.IsSuccess ? tracker.ResolveAll(rows.Value!) : rows;
    }

    private async ValueTask<Result<List<T>>> ReadListAsync(CancellationToken ct)
    {
        if (TryPlanned(CompiledTerminal.List, out var planned, out var spec))
        {
            return await _db.QuerySpecAsync(spec, false, (IEntityAccessor<T>)planned.Accessor, planned.Table, planned.Tags, ct, _state.Cache,
                planned.Statement, planned.ColumnOrder).ConfigureAwait(false);
        }

        var plan = BuildSelect();
        if (plan.IsFailure) return plan.Error!;
        var (select, accessor, table) = plan.Value!;
        return await _db.QueryAsync(select, accessor, table, DataTags.TableOnly(table), ct, _state.Cache).ConfigureAwait(false);
    }

    /// <summary>The first row, or null.</summary>
    public async ValueTask<Result<T?>> FirstOrDefaultAsync(CancellationToken ct = default)
    {
        if (_state.Tracker is not { } tracker) return await ReadFirstAsync(ct).ConfigureAwait(false);
        if (tracker.Ready() is { IsFailure: true } notReady) return notReady.Error!;
        var row = await ReadFirstAsync(ct).ConfigureAwait(false);
        return row is { IsSuccess: true, Value: { } found } ? tracker.ResolveOne(found) : row;
    }

    private async ValueTask<Result<T?>> ReadFirstAsync(CancellationToken ct)
    {
        if (TryPlanned(CompiledTerminal.First, out var planned, out var spec))
        {
            return await _db.QueryFirstSpecAsync(spec, (IEntityAccessor<T>)planned.Accessor, planned.Table, planned.Tags, ct, _state.Cache,
                planned.Statement, planned.ColumnOrder).ConfigureAwait(false);
        }

        var plan = BuildSelect(takeOverride: 1);
        if (plan.IsFailure) return plan.Error!;
        var (select, accessor, table) = plan.Value!;
        return await _db.QueryFirstAsync(select, accessor, table, DataTags.TableOnly(table), ct, _state.Cache).ConfigureAwait(false);
    }

    /// <summary>
    /// The only matching row, or null when there is none. More than one matching row is <c>data.validation</c>: use it
    /// where a second row would mean the data or the filter is wrong (at most two rows are read to find out).
    /// </summary>
    public async ValueTask<Result<T?>> SingleOrDefaultAsync(CancellationToken ct = default)
    {
        var rows = await Take(2).ToListAsync(ct).ConfigureAwait(false);
        if (rows.IsFailure) return rows.Error!;
        return rows.Value!.Count switch
        {
            0 => Result<T?>.Success(default),
            1 => rows.Value[0],
            _ => DataErrors.Validation($"More than one {typeof(T).Name} row matches; exactly one was expected."),
        };
    }

    /// <summary>The only row matching <paramref name="predicate"/>, or null; see <see cref="SingleOrDefaultAsync(CancellationToken)"/>.</summary>
    public ValueTask<Result<T?>> SingleOrDefaultAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default) =>
        Where(predicate).SingleOrDefaultAsync(ct);

    /// <summary>The only matching row: <c>data.not_found</c> when there is none, <c>data.validation</c> when there are several.</summary>
    public async ValueTask<Result<T>> SingleAsync(CancellationToken ct = default)
    {
        var row = await SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (row.IsFailure) return row.Error!;
        return row.Value is { } found ? found : DataErrors.NotFound($"No {typeof(T).Name} row matches; exactly one was expected.");
    }

    /// <summary>The only row matching <paramref name="predicate"/>; see <see cref="SingleAsync(CancellationToken)"/>.</summary>
    public ValueTask<Result<T>> SingleAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default) =>
        Where(predicate).SingleAsync(ct);

    /// <summary>The first row matching <paramref name="predicate"/>, or null.</summary>
    public ValueTask<Result<T?>> FirstOrDefaultAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default) =>
        Where(predicate).FirstOrDefaultAsync(ct);

    /// <summary>Number of matching rows (Take/Skip are ignored).</summary>
    public async ValueTask<Result<long>> CountAsync(CancellationToken ct = default)
    {
        var count = await AggregateAsync<long>(SqlAggregate.LongCount, null, ct).ConfigureAwait(false);
        return count.IsSuccess ? Result<long>.Success(count.Value ?? 0) : count.Error!;
    }

    /// <summary>True when any row matches.</summary>
    public async ValueTask<Result<bool>> AnyAsync(CancellationToken ct = default)
    {
        if (_state.Take == 0) return Result<bool>.Success(false);   // Take(0) has no rows
        var plan = PlanAny();
        if (plan.IsFailure) return plan.Error!;
        var (select, _, table) = plan.Value!;
        var rows = await _db.QueryAsync<long>(select, null, table, DataTags.TableOnly(table), ct, _state.Cache).ConfigureAwait(false);
        return rows.IsSuccess ? Result<bool>.Success(rows.Value!.Count > 0) : rows.Error!;
    }

    /// <summary>
    /// <c>SELECT 1 ... LIMIT 1</c> over this query's rows. Skip counts, as in .NET: <c>Skip(5).AnyAsync()</c> asks for a sixth
    /// row (in the query's order, or key order). Take only matters when it is 0.
    /// </summary>
    private Result<(SelectStatement Select, IEntityAccessor<T> Accessor, string Table)> PlanAny()
    {
        var plan = BuildSelect(projectKeyOnly: true, takeOverride: Math.Min(_state.Take ?? 1, 1));
        if (plan.IsFailure) return plan;
        var (select, accessor, table) = plan.Value!;
        // Without an offset the order decides nothing.
        return (select with { Projection = [new ProjectionItem(new LiteralExpr(1))], OrderBy = select.Offset is null ? [] : select.OrderBy }, accessor, table);
    }

    /// <summary>True when any row matches <paramref name="predicate"/>.</summary>
    public ValueTask<Result<bool>> AnyAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default) => Where(predicate).AnyAsync(ct);

    /// <summary>Largest value of <paramref name="selector"/>, or null when no row matches.</summary>
    public ValueTask<Result<TValue?>> MaxAsync<TValue>(Expression<Func<T, TValue>> selector, CancellationToken ct = default) where TValue : struct =>
        AggregateAsync<TValue>(SqlAggregate.Max, selector, ct);

    /// <summary>Smallest value of <paramref name="selector"/>, or null when no row matches.</summary>
    public ValueTask<Result<TValue?>> MinAsync<TValue>(Expression<Func<T, TValue>> selector, CancellationToken ct = default) where TValue : struct =>
        AggregateAsync<TValue>(SqlAggregate.Min, selector, ct);

    /// <summary>Sum of <paramref name="selector"/> (zero when no row matches).</summary>
    public async ValueTask<Result<TValue>> SumAsync<TValue>(Expression<Func<T, TValue>> selector, CancellationToken ct = default)
        where TValue : struct, INumber<TValue>
    {
        var sum = await AggregateAsync<TValue>(SqlAggregate.Sum, selector, ct).ConfigureAwait(false);
        return sum.IsSuccess ? Result<TValue>.Success(sum.Value ?? TValue.Zero) : sum.Error!;
    }

    /// <summary>Average of <paramref name="selector"/>, or null when no row matches.</summary>
    public ValueTask<Result<double?>> AverageAsync<TValue>(Expression<Func<T, TValue>> selector, CancellationToken ct = default)
        where TValue : struct, INumber<TValue> =>
        AggregateAsync<double>(SqlAggregate.Average, selector, ct);

    /// <summary>Average of a decimal <paramref name="selector"/>, or null when no row matches.</summary>
    public ValueTask<Result<decimal?>> AverageAsync(Expression<Func<T, decimal>> selector, CancellationToken ct = default) =>
        AggregateAsync<decimal>(SqlAggregate.Average, selector, ct);

    private async ValueTask<Result<TValue?>> AggregateAsync<TValue>(SqlAggregate aggregate, LambdaExpression? selector, CancellationToken ct)
        where TValue : struct
    {
        // Only CountAsync documents that it ignores paging; any other aggregate over "the first n rows" would silently cover all rows.
        if (aggregate != SqlAggregate.LongCount && HasPaging)
            return DataErrors.Validation(
                "Take and Skip cannot be combined with Sum, Min, Max or Average: the aggregate is computed over every matching row. Filter the rows with Where instead.");
        var plan = BuildSelect(ignorePaging: true);
        if (plan.IsFailure) return plan.Error!;
        var (select, accessor, table) = plan.Value!;

        SqlExpr? operand = null;
        if (selector is not null)
        {
            var scope = Scope(accessor.Map, selector.Parameters[0]);
            var value = aggregate is SqlAggregate.Min or SqlAggregate.Max
                ? SqlTranslator.TranslateOrdered(selector, scope) : SqlTranslator.TranslateNumber(selector, scope);
            if (value.IsFailure) return value.Error!;
            operand = value.Value;
            if (aggregate == SqlAggregate.Sum) operand = ExpressionTranslator.WidenInteger(selector.Body, operand!);
            // AVG over an integer column truncates on SQL Server; promote it first, as the grouped Average does.
            if (aggregate == SqlAggregate.Average && SqlTranslator.IsIntegerValued(selector.Body, scope))
                operand = new BinaryExpr(SqlBinaryOperator.Multiply, operand!, new LiteralExpr(1.0m));
        }

        var statement = select with { Projection = [new ProjectionItem(new AggregateExpr(aggregate, operand))], OrderBy = [] };
        // Read as TValue? so an aggregate over no rows (SQL NULL) stays null instead of becoming 0.
        var result = await _db.ScalarAsync<TValue?>(statement, table, DataTags.TableOnly(table), ct, _state.Cache).ConfigureAwait(false);
        return result.IsSuccess ? Result<TValue?>.Success(result.Value) : result.Error!;
    }

    // ── Paging and streaming ────────────────────────────────────────────────

    /// <summary>
    /// One page (offset paging). The total is counted only when <paramref name="withTotal"/> is true;
    /// <see cref="PagedResult{T}.HasMore"/> is always set. Prefer <see cref="ToCursorPageAsync"/> for deep paging.
    /// </summary>
    public async ValueTask<Result<PagedResult<T>>> ToPagedListAsync(int page, int pageSize, bool withTotal = false, CancellationToken ct = default)
    {
        if (page < 1 || pageSize < 1) return DataErrors.Validation("Page and page size must be at least 1.");
        var offset = (page - 1L) * pageSize;
        if (offset > int.MaxValue || pageSize == int.MaxValue)
            return DataErrors.Validation($"Page {page} with page size {pageSize} is beyond the rows a query can skip; use cursor paging for deep pages.");
        var rows = await Skip((int)offset).Take(pageSize + 1).ToListAsync(ct).ConfigureAwait(false);
        if (rows.IsFailure) return rows.Error!;
        var items = rows.Value!;
        var hasMore = items.Count > pageSize;
        if (hasMore) items.RemoveAt(items.Count - 1);

        long? total = null;
        if (withTotal)
        {
            var count = await CountAsync(ct).ConfigureAwait(false);
            if (count.IsFailure) return count.Error!;
            total = count.Value;
        }
        return new PagedResult<T>(items, page, pageSize, total, hasMore);
    }

    /// <summary>
    /// Keyset paging: the next <paramref name="pageSize"/> rows after <paramref name="after"/> (a cursor from the previous
    /// page). The order (property sorts only) is completed with the primary key, so pages never skip or repeat rows
    /// while data changes, and the cost does not grow with depth.
    /// </summary>
    public ValueTask<Result<CursorPage<T>>> ToCursorPageAsync(int pageSize, string? after = null, CancellationToken ct = default) =>
        CursorPageAsync(pageSize, after, backward: false, ct);

    /// <summary>
    /// Keyset paging backwards: the <paramref name="pageSize"/> rows in front of <paramref name="before"/> (the
    /// <see cref="CursorPage{T}.PreviousCursor"/> of a page), in the query's order. Its
    /// <see cref="CursorPage{T}.PreviousCursor"/> is null once the first row has been reached.
    /// </summary>
    public ValueTask<Result<CursorPage<T>>> ToCursorPageBeforeAsync(int pageSize, string before, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(before);
        return CursorPageAsync(pageSize, before, backward: true, ct);
    }

    private async ValueTask<Result<CursorPage<T>>> CursorPageAsync(int pageSize, string? after, bool backward, CancellationToken ct)
    {
        if (pageSize is < 1 or int.MaxValue) return DataErrors.Validation("Cursor page size must be between 1 and Int32.MaxValue - 1.");
        var accessor = EntityAccessorRegistry.Get<T>();
        if (accessor.IsFailure) return accessor.Error!;
        var map = accessor.Value!.Map;
        if (map.Key.IsEmpty) return DataErrors.NoPrimaryKey(map.ClrType.Name);

        List<(ColumnMap Column, bool Descending)> order = [];
        foreach (var sort in _state.Order)
        {
            var body = sort.Key.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : sort.Key.Body;
            if (body is not MemberExpression { Expression: ParameterExpression } member || map.FindProperty(member.Member.Name) is not { } column)
                return DataErrors.Validation("Cursor paging can only order by mapped properties.");
            if (order.All(o => o.Column != column)) order.Add((column, sort.Descending));
        }
        // The next cursor is read from the last entity of the page: a sort column that is not loaded has no value there.
        foreach (var lambda in _state.Excluded)
        {
            var body = lambda.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : lambda.Body;
            if (body is MemberExpression { Expression: ParameterExpression } member && order.Any(o => o.Column.PropertyName == member.Member.Name))
                return DataErrors.Validation($"Cursor paging cannot order by '{member.Member.Name}' while it is excluded from the result.");
        }
        var lastDescending = order.Count > 0 && order[^1].Descending;
        foreach (var key in map.Key.Columns)
            if (order.All(o => o.Column != key)) order.Add((key, lastDescending));

        var fingerprint = typeof(T).Name + ":" + string.Join(",", order.Select(o => o.Column.PropertyName + (o.Descending ? "-" : "+")));
        // Reading backwards is reading the reversed order forwards; the rows are turned around again below.
        if (backward) order = order.Select(o => (o.Column, !o.Descending)).ToList();
        var signingKey = _db.CursorSigningKey;
        var signingScope = signingKey is null || map.TenantKey is null ? null : Convert.ToString(_db.Options.TenantAccessor?.CurrentTenant, System.Globalization.CultureInfo.InvariantCulture);
        var names = map.GetNames(_db.NamingPolicy);
        var alias = _state.Correlated ? Alias : null;

        var plan = With(_state with { Take = null, Skip = null }).BuildSelect();
        if (plan.IsFailure) return plan.Error!;
        var (select, _, table) = plan.Value!;
        select = select with
        {
            OrderBy = order.Select(o => new OrderItem(
                SqlTranslator.Ordered(new ColumnExpr(names.Of(o.Column), alias), o.Column.ValueType, _db.Provider.Dialect), o.Descending)).ToArray(),
            Limit = LimitParam(pageSize + 1),
            Offset = null,
        };

        if (after is not null)
        {
            var values = CursorToken.Decode(after, fingerprint, order.Select(o => CursorConverter(o.Column)?.StoreType ?? o.Column.ClrType).ToArray(), signingKey, signingScope);
            if (values.IsFailure) return values.Error!;
            try
            {
                // Back to the model value (a typed id), which is what the column binds.
                for (var i = 0; i < order.Count; i++)
                    if (values.Value![i] is { } stored && CursorConverter(order[i].Column) is { } converter)
                        values.Value[i] = converter.FromStoreObject(stored);
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException)
            {
                return DataErrors.InvalidCursor("The cursor is not valid.");
            }
            SqlExpr? seek = null;
            for (var i = 0; i < order.Count; i++)
            {
                var current = new ColumnExpr(names.Of(order[i].Column), alias);
                var nullsFirst = _db.Provider.Dialect.NullsFirstAscending != order[i].Descending;
                var value = values.Value![i];
                if (value is null && !nullsFirst) continue;
                SqlExpr? branch = null;
                for (var j = 0; j < i; j++)
                {
                    var prefix = new ColumnExpr(names.Of(order[j].Column), alias);
                    branch = ReadPlanner.And(branch, values.Value[j] is { } prefixValue
                        ? new BinaryExpr(SqlBinaryOperator.Equal, prefix, new ParameterExpr(SqlParameterValue.ForColumn(prefixValue, order[j].Column)))
                        : new IsNullExpr(prefix));
                }
                SqlExpr afterValue = value is null
                    ? new IsNullExpr(current, Negated: true)
                    : new BinaryExpr(order[i].Descending ? SqlBinaryOperator.LessThan : SqlBinaryOperator.GreaterThan,
                        SqlTranslator.Ordered(current, order[i].Column.ValueType, _db.Provider.Dialect),
                        new ParameterExpr(SqlParameterValue.ForColumn(value, order[i].Column)));
                if (value is not null && !nullsFirst && order[i].Column.IsNullable)
                    afterValue = new BinaryExpr(SqlBinaryOperator.Or, afterValue, new IsNullExpr(current));
                branch = ReadPlanner.And(branch, afterValue);
                seek = seek is null ? branch : new BinaryExpr(SqlBinaryOperator.Or, seek, branch!);
            }
            select = select with { Where = ReadPlanner.And(select.Where, seek ?? new LiteralExpr(false)) };
        }

        if (_state.Tracker?.Ready() is { IsFailure: true } notReady) return notReady.Error!;
        var rows = await _db.QueryAsync(select, accessor.Value, table, DataTags.TableOnly(table), ct, _state.Cache).ConfigureAwait(false);
        if (rows.IsFailure) return rows.Error!;
        var items = rows.Value!;
        var more = items.Count > pageSize;
        if (more) items.RemoveAt(items.Count - 1);
        if (backward) items.Reverse();
        string Cursor(T row) => CursorToken.Encode(fingerprint, order.Select(o =>
        {
            var value = accessor.Value.GetValue(row, o.Column.Ordinal);
            return value is not null && CursorConverter(o.Column) is { } converter ? converter.ToStoreObject(value) : value;
        }).ToArray(), signingKey, signingScope);
        if (items.Count == 0) return new CursorPage<T>(items, null);
        // In the direction that was read, a further page is known to exist or not; in the other one the cursor that was
        // passed says there was a row.
        var page = backward
            ? new CursorPage<T>(items, Cursor(items[^1])) { PreviousCursor = more ? Cursor(items[0]) : null }
            : new CursorPage<T>(items, more ? Cursor(items[^1]) : null) { PreviousCursor = after is null ? null : Cursor(items[0]) };
        // The cursors come from the values read; a tracked instance may hold edits that are not saved yet.
        _state.Tracker?.ResolveAll(items);
        return page;
    }

    /// <summary>
    /// The converter whose stored form a cursor carries for <paramref name="column"/> (a typed id travels as its number).
    /// Enums are encoded as themselves, with or without a converter.
    /// </summary>
    private static CL.Data.Mapping.Conversion.ValueConverter? CursorConverter(ColumnMap column) =>
        column.ValueType.IsEnum ? null : column.Converter;

    /// <summary>
    /// Streams the rows without buffering them; one connection stays open until enumeration ends. Failures are thrown
    /// as <see cref="DataQueryException"/>, because a stream cannot return a result. Streams bypass the cache, but otherwise
    /// run like any read: interceptors, telemetry, read routing (<see cref="ReadFrom"/>) and retries of the open apply.
    /// </summary>
    public async IAsyncEnumerable<T> AsAsyncEnumerable([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var plan = BuildSelect();
        if (plan.IsFailure) throw new DataQueryException(plan.Error!);
        var (select, accessor, table) = plan.Value!;
        var tracker = _state.Tracker;
        if (tracker?.Ready() is { IsFailure: true } notReady) throw new DataQueryException(notReady.Error!);
        await foreach (var row in _db.StreamAsync(select, accessor, table, ct).ConfigureAwait(false))
            yield return tracker is null ? row : tracker.ResolveOne(row);
    }

    // ── Set-based writes ────────────────────────────────────────────────────

    /// <summary>
    /// Deletes every matching row in one statement: a soft delete for <c>[SoftDelete]</c> entities unless
    /// <paramref name="hard"/>. Returns the number of rows affected.
    /// </summary>
    public async ValueTask<Result<int>> DeleteAsync(bool hard = false, CancellationToken ct = default)
    {
        var accessor = EntityAccessorRegistry.Get<T>();
        if (accessor.IsFailure) return accessor.Error!;
        var map = accessor.Value!.Map;
        if (UnfilteredWrite("delete", _state.Take is not null) is { } unfiltered) return unfiltered;
        var where = BuildWhere(map, alias: null);
        if (where.IsFailure) return where.Error!;

        // Batched deletes: Where(...).OrderBy(...).Take(n) deletes at most n rows, oldest (or whatever the order says) first.
        if (_state.Skip is > 0) return DataErrors.Validation("A set-based delete cannot Skip rows; use OrderBy and Take to delete in batches.");
        List<OrderItem> order = [];
        foreach (var sort in _state.Order)
        {
            var key = SqlTranslator.TranslateOrdered(sort.Key, Scope(map, sort.Key.Parameters[0], alias: null));
            if (key.IsFailure) return key.Error!;
            order.Add(new OrderItem(key.Value!, sort.Descending));
        }
        var limit = _state.Take is { } take ? LimitParam(take) : null;

        var ctx = _db.WriteContext;
        var names = map.GetNames(ctx.Policy);
        var table = WritePlanner.TableOf(map, names, ctx);
        SqlStatement statement;
        if (!hard && map.SoftDelete is { } soft)
        {
            if (limit is not null)
                return DataErrors.Validation($"A limited soft delete is not supported; {typeof(T).Name} is [SoftDelete], so delete hard (hard: true) or without Take.");
            var now = ctx.Time.GetUtcNow();
            List<SetItem> set = [new SetItem(names.Of(soft), TimeParam(soft, now))];
            if (map.UpdatedAt is { } updatedAt) set.Add(new SetItem(names.Of(updatedAt), TimeParam(updatedAt, now)));
            if (map.UpdatedBy is { } updatedBy && ctx.User is not null)
                set.Add(new SetItem(names.Of(updatedBy), new ParameterExpr(SqlParameterValue.ForColumn(ctx.User, updatedBy))));
            WritePlanner.AddVersionIncrement(map, names, set);
            statement = new UpdateStatement(table, set) { Where = where.Value };
        }
        else
        {
            statement = new DeleteStatement(table)
            {
                Where = where.Value,
                Limit = limit,
                OrderBy = limit is null ? [] : order,
                KeyColumns = map.Key.Columns.Select(names.Of).ToArray(),
            };
        }

        var command = new WriteCommand(statement, WriteKind.Delete, names.Table, 0, DataTags.TableOnly(names.Table));
        return await _db.ExecuteWritesAsync([command], Array.Empty<T>(), accessor.Value!, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates every matching row in one statement. <paramref name="setter"/> is a member initializer whose values may use
    /// the row's columns: <c>q.UpdateAsync(p =&gt; new Product { Stock = p.Stock - 1, Name = newName })</c>. Audit columns are
    /// written and integer concurrency tokens bumped. Returns the number of rows affected.
    /// </summary>
    public async ValueTask<Result<int>> UpdateAsync(Expression<Func<T, T>> setter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(setter);
        var accessor = EntityAccessorRegistry.Get<T>();
        if (accessor.IsFailure) return accessor.Error!;
        var map = accessor.Value!.Map;

        if (_state.Take is not null || _state.Skip is not null)
            return DataErrors.Validation("A set-based update cannot use Take or Skip; it updates every matching row (use UpdateAndGetAsync to claim a limited set).");
        if (UnfilteredWrite("update") is { } unfiltered) return unfiltered;
        var where = BuildWhere(map, alias: null);
        if (where.IsFailure) return where.Error!;
        var set = BuildSet(map, setter);
        if (set.IsFailure) return set.Error!;

        var names = map.GetNames(_db.NamingPolicy);
        var statement = new UpdateStatement(_db.TableOf(map, names), set.Value!) { Where = where.Value };
        var command = new WriteCommand(statement, WriteKind.Update, names.Table, 0, DataTags.TableOnly(names.Table));
        return await _db.ExecuteWritesAsync([command], Array.Empty<T>(), accessor.Value!, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Locks the matching rows, updates them with <paramref name="setter"/> and returns them as updated, atomically. With
    /// <c>Take</c>, <c>OrderBy</c> and <c>ForUpdate(LockWait.SkipLocked)</c> this claims work from a queue:
    /// <c>q.Where(j =&gt; j.State == Pending).OrderBy(j =&gt; j.Id).Take(1).ForUpdate(LockWait.SkipLocked).UpdateAndGetAsync(j =&gt; new Job { State = Running })</c>.
    /// Runs in the current transaction, or in its own.
    /// </summary>
    public async ValueTask<Result<List<T>>> UpdateAndGetAsync(Expression<Func<T, T>> setter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(setter);
        if (UnfilteredWrite("update", _state.Take is not null) is { } unfiltered) return unfiltered;
        if (_db.Transaction is null)
            return await _db.InTransactionAsync((tx, token) => new QueryBuilder<T>(tx.Db, _state).UpdateAndGetAsync(setter, token), ct: ct)
                .ConfigureAwait(false);

        var accessor = EntityAccessorRegistry.Get<T>();
        if (accessor.IsFailure) return accessor.Error!;
        var map = accessor.Value!.Map;
        if (map.Key.IsEmpty) return DataErrors.NoPrimaryKey(map.ClrType.Name);
        var set = BuildSet(map, setter);
        if (set.IsFailure) return set.Error!;

        // 1. Lock and read the keys of the rows to update.
        var locked = With(_state with { Lock = _state.Lock ?? new LockClause(LockMode.Update) }).BuildSelect();
        if (locked.IsFailure) return locked.Error!;
        var (select, _, table) = locked.Value!;
        var names = map.GetNames(_db.NamingPolicy);
        var alias = select.From.Alias;
        var keyColumns = map.Key.Columns;
        var keys = await _db.QueryProjectedAsync(
            select with { Projection = keyColumns.Select((c, i) => new ProjectionItem(new ColumnExpr(names.Of(c), alias), "k" + i)).ToArray() },
            reader => EntityKey.Of(keyColumns.Select((c, i) => c.Converter is { } converter
                ? converter.FromStoreObject(ValueConversion.FromDb(reader.GetValue(i), converter.StoreType)!)   // a typed id
                : ValueConversion.FromDb(reader.GetValue(i), c.ValueType)).ToArray()),
            table, DataTags.TableOnly(table), ct).ConfigureAwait(false);
        if (keys.IsFailure) return keys.Error!;
        if (keys.Value!.Count == 0) return Result<List<T>>.Success([]);

        var template = new UpdateStatement(_db.TableOf(map, names), set.Value!);
        var rendered = _db.Render(template);
        if (rendered.IsFailure) return rendered.Error!;
        var limit = _db.Provider.Capabilities.ParameterLimit;
        // The re-read on providers without RETURNING adds a tenant predicate.
        var reserved = Math.Max(rendered.Value!.Parameters.Count, map.TenantKey is null ? 0 : 1);
        var batchSize = Math.Min(_db.Config.MaxBatchSize, (limit - reserved) / keyColumns.Count);
        if (batchSize < 1) return DataErrors.ParameterLimit(reserved + keyColumns.Count, limit);
        // Composite predicates use one OR per key. Leave room for each key's ANDs under SQLite's expression-depth limit.
        if (keyColumns.Count > 1) batchSize = Math.Min(batchSize, 256);

        if (keys.Value.Count <= batchSize)
            return await UpdateKeyBatchAsync(keys.Value, template, accessor.Value!, table, ct).ConfigureAwait(false);

        var tx = _db.Transaction;
        var savepoint = "cl_" + Guid.NewGuid().ToString("N")[..29];
        var marked = await tx.SavepointAsync(savepoint, ct).ConfigureAwait(false);
        if (marked.IsFailure) return marked.Error!;
        var complete = false;
        try
        {
            var rows = new List<T>(keys.Value.Count);
            foreach (var batch in keys.Value.Chunk(batchSize))
            {
                var updated = await UpdateKeyBatchAsync(batch, template, accessor.Value!, table, ct).ConfigureAwait(false);
                if (updated.IsFailure) return updated.Error!;
                rows.AddRange(updated.Value!);
            }
            var released = await tx.ReleaseSavepointAsync(savepoint, ct).ConfigureAwait(false);
            if (released.IsFailure) return released.Error!;
            complete = true;
            return rows;
        }
        finally
        {
            if (!complete)
            {
                var rolledBack = await tx.RollbackToSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
                if (rolledBack.IsSuccess) await tx.ReleaseSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
                else await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private async ValueTask<Result<List<T>>> UpdateKeyBatchAsync(IReadOnlyList<EntityKey> batch, UpdateStatement template,
        IEntityAccessor<T> accessor, string table, CancellationToken ct)
    {
        var map = accessor.Map;
        var names = map.GetNames(_db.NamingPolicy);
        var keyColumns = map.Key.Columns;
        // 2. Update exactly those rows; 3. return them (RETURNING, or a re-read on the same transaction).
        SqlExpr byKeys = keyColumns.Count == 1
            ? new InListExpr(new ColumnExpr(names.Of(keyColumns[0])),
                batch.Select(k => (SqlExpr)new ParameterExpr(SqlParameterValue.ForColumn(k[0], keyColumns[0]))).ToArray())
            : batch.Select(k => WritePlanner.KeyPredicate(map, names, k)).Aggregate((l, r) => new BinaryExpr(SqlBinaryOperator.Or, l, r));
        var update = template with { Where = byKeys };

        if (_db.Provider.Capabilities.Returning && !_db.ReadsBack(table))
        {
            var returned = await _db.QueryAsync(update with { Returning = map.Columns.Select(names.Of).ToArray() }, accessor, table,
                DataTags.TableOnly(table), ct).ConfigureAwait(false);
            if (returned.IsSuccess || !_db.NoteReadsBack(table, returned.Error!)) return returned;
        }

        var command = new WriteCommand(update, WriteKind.Update, names.Table, 0, DataTags.TableOnly(names.Table));
        var updated = await _db.ExecuteWritesAsync([command], Array.Empty<T>(), accessor, ct).ConfigureAwait(false);
        if (updated.IsFailure) return updated.Error!;
        var reread = ReadPlanner.Select(_db, map, byKeys, includeDeleted: true, ignore: FilterSelection.All);   // show the updated rows even if they no longer match
        if (reread.IsFailure) return reread.Error!;
        return await _db.QueryAsync(reread.Value!, accessor, table, DataTags.TableOnly(table), ct).ConfigureAwait(false);
    }

    /// <summary>The SET list of a member-initializer setter, plus audit columns and the concurrency token.</summary>
    private Result<List<SetItem>> BuildSet(EntityMap map, Expression<Func<T, T>> setter)
    {
        if (setter.Body is not MemberInitExpression init || init.Bindings.Count == 0)
            return DataErrors.TranslationFailed("The setter must be a member initializer: x => new T { Prop = value, ... }.", setter.ToString());

        var ctx = _db.WriteContext;
        var names = map.GetNames(ctx.Policy);
        var scope = new TranslationScope(_db.Provider.Dialect, _db.NamingPolicy).Bind(setter.Parameters[0], map, null);
        List<SetItem> set = [];
        foreach (var binding in init.Bindings)
        {
            if (binding is not MemberAssignment assignment || map.FindProperty(assignment.Member.Name) is not { } column)
                return DataErrors.TranslationFailed($"'{binding.Member.Name}' is not a mapped property of {typeof(T).Name}.");
            if (column.Has(ColumnRoles.Key) || column.Has(ColumnRoles.TenantKey))
                return DataErrors.Validation($"'{column.PropertyName}' is a key or tenant column and cannot be updated in bulk.");
            var value = SqlTranslator.TranslateAssignment(assignment.Expression, scope, column);
            if (value.IsFailure) return value.Error!;
            set.Add(new SetItem(names.Of(column), value.Value!));
        }

        var now = ctx.Time.GetUtcNow();
        if (map.UpdatedAt is { } updatedAt && set.All(s => s.Column != names.Of(updatedAt)))
            set.Add(new SetItem(names.Of(updatedAt), TimeParam(updatedAt, now)));
        if (map.UpdatedBy is { } updatedBy && ctx.User is not null && set.All(s => s.Column != names.Of(updatedBy)))
            set.Add(new SetItem(names.Of(updatedBy), new ParameterExpr(SqlParameterValue.ForColumn(ctx.User, updatedBy))));
        WritePlanner.AddVersionIncrement(map, names, set);
        return set;
    }

    // ── Planning ────────────────────────────────────────────────────────────

    /// <summary>
    /// The command of this query from a statement plan: the SQL rendered for an earlier query of the same shape, with this
    /// query's captured values bound. False when the shape is not planned (subqueries, locking reads, shapes whose SQL
    /// depends on values in ways a plan cannot describe, the plan cache turned off); the caller then builds the statement.
    /// A query that fails to build is never planned, so its error is reported by the ordinary path.
    /// </summary>
    private bool TryPlanned(CompiledTerminal terminal, out StatementPlan plan, out CommandSpec spec)
    {
        plan = null!;
        spec = default;
        var state = _state;
        if (!QueryPlanCache.Enabled || state.Correlated || state.Subqueries.Count > 0 || state.Lock is not null
            || SqlTranslator.Compiling is not null || StatementPlanCache.Bypass)
            return false;
        var registered = EntityAccessorRegistry.Get<T>();
        if (registered.IsFailure) return false;
        var map = registered.Value!.Map;

        // The shape: everything the SQL text depends on, except what the plan checks itself (mapping, tenant, standing filters).
        var hasher = ShapeHasher.ForThread();
        hasher.Begin(map);
        hasher.Add((int)terminal);
        hasher.Add((state.IncludeDeleted ? 1 : 0) | (state.Ignore.IgnoreAll ? 2 : 0) | (state.Take is not null ? 4 : 0)
            | (state.Skip is not null ? 8 : 0) | (state.Skip is > 0 ? 16 : 0) | (state.Take == 0 ? 32 : 0));
        if (state.Ignore.Names is { } ignored)
        {
            hasher.Add(ignored.Count);
            foreach (var name in ignored) hasher.Add(name);
        }
        hasher.Add(state.Filters.Count);
        for (var i = 0; i < state.Filters.Count; i++) hasher.Add(state.Filters[i].Lambda);
        hasher.Add(state.Order.Count);
        for (var i = 0; i < state.Order.Count; i++)
        {
            hasher.Add(state.Order[i].Descending ? 1 : 0);
            hasher.Add(state.Order[i].Key);
        }
        hasher.Add(state.Excluded.Count);
        for (var i = 0; i < state.Excluded.Count; i++) hasher.Add(state.Excluded[i]);
        if (hasher.Finish() is not { } shape) return false;

        // The captured values, in the order the shape was walked.
        var slots = hasher.Slots;
        var captured = slots.Count == 0 ? [] : new object?[slots.Count];
        for (var i = 0; i < captured.Length; i++) captured[i] = slots[i].Value;

        var cache = StatementPlanCache.For(_db.Root);
        var tenant = _db.CurrentTenant;
        var filters = _db.Options.Filters;
        if (cache.TryGet(shape, out var plans))
        {
            if (plans.Length == 0) return false;   // known not to be plannable
            foreach (var candidate in plans)
            {
                if (!candidate.Fits(map, tenant, filters) || !candidate.Roots.TryEvaluate(captured, out var values)) continue;
                spec = candidate.Bind(values, state.Take, state.Skip, tenant);
                plan = candidate;
                StatementPlanCache.Reused++;
                return true;
            }
            if (plans.Length >= StatementPlanCache.MaxVariants) return false;
        }

        // Not planned yet: build the statement once while recording how it reads the captured values.
        System.Linq.Expressions.ConstantExpression[] constants = [.. slots];   // the hasher is reused by the translations below
        var recorder = new PlanRecorder();
        Result<(SelectStatement Select, IEntityAccessor<T> Accessor, string Table)> built;
        var previous = SqlTranslator.Compiling;
        SqlTranslator.Compiling = recorder;
        try
        {
            built = PlanTerminal(terminal);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
        finally
        {
            SqlTranslator.Compiling = previous;
        }
        if (built.IsFailure) return false;
        if (recorder.IsUncacheable)
        {
            cache.MarkUnplannable(shape);
            return false;
        }

        var (select, accessor, table) = built.Value!;
        var rendered = _db.Render(select);
        if (rendered.IsFailure) return false;

        var roots = recorder.CompileRoots(constants);
        var byValue = new Dictionary<SqlParameterValue, (int Root, Func<object?, SqlParameterValue> Binder)>(ReferenceEqualityComparer.Instance);
        foreach (var (parameter, slot) in roots.Slots) byValue[parameter.Value] = slot;
        // A first-row read limits itself to one row; only a list read takes its limit from the query.
        var take = terminal == CompiledTerminal.List ? (select.Limit as ParameterExpr)?.Value : null;
        var skip = (select.Offset as ParameterExpr)?.Value;
        // Without registered filters the tenant is only in the tenant condition, so one plan serves every tenant.
        var anyTenant = map.TenantKey is { } tenantColumn && recorder.Tenants.Count > 0 && !_db.Options.Filters.Any(f => f.AppliesTo(map.ClrType))
            ? tenantColumn : null;
        var parameters = new PlanParameter[rendered.Value!.Parameters.Count];
        for (var i = 0; i < parameters.Length; i++)
        {
            var value = rendered.Value.Parameters[i];
            parameters[i] = byValue.TryGetValue(value, out var source) ? new PlanParameter(PlanParameterKind.Root, null, source.Root, source.Binder)
                : anyTenant is not null && recorder.Tenants.Contains(value) ? new PlanParameter(PlanParameterKind.Tenant, null, -1, null)
                : ReferenceEquals(value, take) ? new PlanParameter(PlanParameterKind.Take, null, -1, null)
                : ReferenceEquals(value, skip) ? new PlanParameter(PlanParameterKind.Skip, null, -1, null)
                : new PlanParameter(PlanParameterKind.Fixed, value, -1, null);
        }

        var created = new StatementPlan(rendered.Value.Text, parameters, roots)
        {
            Map = map,
            Tenant = tenant,
            AnyTenant = anyTenant,
            Filters = filters,
            Accessor = accessor,
            Table = table,
            Tags = DataTags.TableOnly(table),
            ColumnOrder = _db.SelectsColumnsInOrder(select, accessor.Map),
            Statement = select,
        };
        if (!created.Roots.TryEvaluate(captured, out var first)) return false;
        cache.Add(shape, created);
        spec = created.Bind(first, state.Take, state.Skip, tenant);
        plan = created;
        return true;
    }

    private Result<(SelectStatement Select, IEntityAccessor<T> Accessor, string Table)> BuildSelect(bool projectKeyOnly = false,
        bool ignorePaging = false, int? takeOverride = null)
    {
        var accessor = EntityAccessorRegistry.Get<T>();
        if (accessor.IsFailure) return accessor.Error!;
        var map = accessor.Value!.Map;
        var names = map.GetNames(_db.NamingPolicy);
        var alias = _state.Correlated ? Alias : null;

        var where = BuildWhere(map, alias);
        if (where.IsFailure) return where.Error!;
        // BuildWhere already holds the standing filters this query asked for; build the statement directly instead of
        // through ReadPlanner.Select, which would translate every filter again (the ignored ones too) only to be replaced.
        var statement = new SelectStatement(_db.TableOf(map, names, alias))
        {
            Projection = names.Projection(alias),
            Where = where.Value,
        };

        if (_state.Excluded.Count > 0 && !projectKeyOnly)
        {
            HashSet<string> excluded = [];
            foreach (var lambda in _state.Excluded)
            {
                var body = lambda.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : lambda.Body;
                if (body is not MemberExpression { Expression: ParameterExpression } member || map.FindProperty(member.Member.Name) is not { } column)
                    return DataErrors.Validation($"'{lambda}' is not a mapped property of {typeof(T).Name}.");
                if (column.Has(ColumnRoles.Key))
                    return DataErrors.Validation($"Key column '{column.PropertyName}' cannot be excluded.");
                excluded.Add(column.PropertyName);
            }
            statement = statement with
            {
                Projection = map.Columns.Where(c => !excluded.Contains(c.PropertyName))
                    .Select(c => new ProjectionItem(new ColumnExpr(names.Of(c), alias))).ToArray(),
            };
        }

        if (_state.Order.Count > 0)
        {
            List<OrderItem> order = [];
            foreach (var sort in _state.Order)
            {
                var key = SqlTranslator.TranslateOrdered(sort.Key, Scope(map, sort.Key.Parameters[0], alias));
                if (key.IsFailure) return key.Error!;
                order.Add(new OrderItem(key.Value!, sort.Descending));
            }
            statement = statement with { OrderBy = order };
        }

        if (_state.Lock is { } lockClause && !projectKeyOnly)
        {
            if (_db.Transaction is null)
                return DataErrors.Validation("Locking reads (ForUpdate/ForShare) need a transaction.");
            if (lockClause.Wait == LockWait.SkipLocked && !_db.Provider.Capabilities.SkipLocked && _db.Provider.Capabilities.RowLocks)
                return DataErrors.Unsupported($"Provider '{_db.Provider.Name}' cannot skip locked rows.");
            statement = statement with { Lock = lockClause };
        }

        var take = _state.Take == 0 ? 0 : takeOverride ?? _state.Take;
        if (!ignorePaging && (take is not null || _state.Skip is not null))
        {
            statement = statement with
            {
                OrderBy = statement.OrderBy.Count > 0 || _state.Skip is null ? statement.OrderBy : ReadPlanner.KeyOrder(map, names, alias),
                Limit = take is { } count ? LimitParam(count) : null,
                Offset = take != 0 && _state.Skip is > 0 ? LimitParam(_state.Skip.Value) : null,
            };
        }

        return (statement, accessor.Value!, names.Table);
    }

    /// <summary>The query's WHERE: its conditions, subqueries and the entity's standing filters.</summary>
    private Result<SqlExpr?> BuildWhere(EntityMap map, string? alias)
    {
        // Set-based writes do not alias their target; correlated subqueries then qualify outer columns by table name.
        var outer = alias ?? (_state.Correlated ? map.GetNames(_db.NamingPolicy).Table : null);
        SqlExpr? where = null;

        foreach (var filter in _state.Filters)
        {
            if (filter.Inner is null)
            {
                var translated = SqlTranslator.TranslatePredicate(filter.Lambda, Scope(map, filter.Lambda.Parameters[0], outer));
                if (translated.IsFailure) return translated.Error!;
                where = ReadPlanner.And(where, translated.Value);
                continue;
            }

            var exists = Correlated(map, outer, filter);
            if (exists.IsFailure) return exists.Error!;
            where = ReadPlanner.And(where, exists.Value);
        }

        foreach (var sub in _state.Subqueries)
        {
            var inner = MapOf(sub.Inner);
            if (inner.IsFailure) return inner.Error!;
            var outerKey = SqlTranslator.TranslateValue(sub.Key, Scope(map, sub.Key.Parameters[0], outer));
            if (outerKey.IsFailure) return outerKey.Error!;

            var innerScope = new TranslationScope(_db.Provider.Dialect, _db.NamingPolicy).Bind(sub.InnerKey.Parameters[0], inner.Value!, "i0");
            var innerKey = SqlTranslator.TranslateValue(sub.InnerKey, innerScope);
            if (innerKey.IsFailure) return innerKey.Error!;
            SqlExpr? innerWhere = null;
            if (sub.InnerFilter is not null)
            {
                var filterScope = new TranslationScope(_db.Provider.Dialect, _db.NamingPolicy).Bind(sub.InnerFilter.Parameters[0], inner.Value!, "i0");
                var translated = SqlTranslator.TranslatePredicate(sub.InnerFilter, filterScope);
                if (translated.IsFailure) return translated.Error!;
                innerWhere = translated.Value;
            }

            var innerSelect = ReadPlanner.Select(_db, inner.Value!, innerWhere, includeDeleted: false, "i0");
            if (innerSelect.IsFailure) return innerSelect.Error!;
            var subquery = innerSelect.Value! with { Projection = [new ProjectionItem(innerKey.Value!)] };
            // x NOT IN (..., NULL) is never true: one NULL inner key would silently empty the whole result.
            if (sub.Negated) subquery = subquery with { Where = ReadPlanner.And(subquery.Where, new IsNullExpr(innerKey.Value!, Negated: true)) };
            where = ReadPlanner.And(where, new InSubqueryExpr(outerKey.Value!, subquery, sub.Negated));
        }

        var standing = ReadPlanner.Filters(_db, map, _state.IncludeDeleted, outer, _state.Ignore);
        if (standing.IsFailure) return standing.Error!;
        return Result<SqlExpr?>.Success(ReadPlanner.And(where, standing.Value));
    }

    private Result<SqlExpr> Correlated(EntityMap outerMap, string? outerAlias, Filter filter)
    {
        var inner = MapOf(filter.Inner!);
        if (inner.IsFailure) return inner.Error!;
        var scope = new TranslationScope(_db.Provider.Dialect, _db.NamingPolicy)
            .Bind(filter.Lambda.Parameters[0], outerMap, outerAlias)
            .Bind(filter.Lambda.Parameters[1], inner.Value!, "i0");
        var correlation = SqlTranslator.TranslatePredicate(filter.Lambda, scope);
        if (correlation.IsFailure) return correlation.Error!;

        var select = ReadPlanner.Select(_db, inner.Value!, correlation.Value, includeDeleted: false, "i0");
        if (select.IsFailure) return select.Error!;
        return new ExistsExpr(select.Value! with { Projection = [new ProjectionItem(new LiteralExpr(1))] }, filter.Negated);
    }

    private static Result<EntityMap> MapOf(Type type) => InnerMaps.Get(type);

    private TranslationScope Scope(EntityMap map, ParameterExpression parameter, string? alias = null) =>
        new TranslationScope(_db.Provider.Dialect, _db.NamingPolicy).Bind(parameter, map, alias ?? (_state.Correlated ? Alias : null));

    private static ParameterExpr LimitParam(long value) => new(SqlParameterValue.Of(value));

    private static ParameterExpr TimeParam(ColumnMap column, DateTimeOffset now) =>
        new(column.ValueType == typeof(DateTime) ? SqlParameterValue.For(now.UtcDateTime, column) : SqlParameterValue.For(now, column));

    private sealed record Filter(LambdaExpression Lambda, Type? Inner, bool Negated);

    private sealed record SubqueryFilter(LambdaExpression Key, Type Inner, LambdaExpression InnerKey, LambdaExpression? InnerFilter, bool Negated);

    private sealed record Sort(LambdaExpression Key, bool Descending);

    private sealed record QueryState
    {
        public static readonly QueryState Empty = new();
        public IReadOnlyList<Filter> Filters { get; init; } = [];
        public IReadOnlyList<SubqueryFilter> Subqueries { get; init; } = [];
        public IReadOnlyList<Sort> Order { get; init; } = [];
        public IReadOnlyList<LambdaExpression> Excluded { get; init; } = [];
        public int? Take { get; init; }
        public int? Skip { get; init; }
        public bool IncludeDeleted { get; init; }
        public FilterSelection Ignore { get; init; }
        public CachePolicy? Cache { get; init; }
        public bool Correlated { get; init; }
        public LockClause? Lock { get; init; }
        public bool AllRows { get; init; }
        public DataUnitOfWork? Tracker { get; init; }
    }
}

/// <summary>Resolves entity maps for types known only at runtime (subquery targets).</summary>
internal static class InnerMaps
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Func<Result<EntityMap>>> Resolvers = new();

    public static Result<EntityMap> Get(Type type) =>
        Resolvers.TryGetValue(type, out var resolve) ? resolve() : DataErrors.EntityNotMapped(type.Name);

    /// <summary>Registers how to resolve <typeparamref name="TInner"/>'s map (called when a subquery mentions it).</summary>
    public static void Ensure<TInner>() =>
        Resolvers.TryAdd(typeof(TInner), static () =>
        {
            var accessor = EntityAccessorRegistry.Get<TInner>();
            return accessor.IsSuccess ? Result<EntityMap>.Success(accessor.Value!.Map) : accessor.Error!;
        });
}
