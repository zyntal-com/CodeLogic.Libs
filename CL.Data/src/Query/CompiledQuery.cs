using System.Collections;
using System.Collections.Concurrent;
using CL.Data.Caching;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Sql;
using CL.Data.Translation;
using CL.Data.Writes;
using CodeLogic.Core.Results;

namespace CL.Data.Query;

/// <summary>Which terminal a compiled query runs.</summary>
internal enum CompiledTerminal { List, First, Count, Any }

/// <summary>Factory for <see cref="CompiledQuery{T, TArgs}"/>.</summary>
public static class CompiledQuery
{
    /// <summary>
    /// Compiles a query once for repeated use. The query is an expression of a <see cref="QueryBuilder{T}"/> chain whose lambdas
    /// may read <typeparamref name="TArgs"/> (a value, tuple or record): <c>CompiledQuery.For&lt;Product, long&gt;((q, id) =&gt; q.Where(p =&gt; p.Id == id))</c>.
    /// Keep the result in a static field: each call then skips building expression trees, translating and rendering SQL,
    /// and only binds the arguments.
    /// </summary>
    public static CompiledQuery<T, TArgs> For<T, TArgs>(Expression<Func<QueryBuilder<T>, TArgs, QueryBuilder<T>>> query) => new(query);
}

/// <summary>
/// A query planned once per database (and tenant) and replayed with new arguments. Argument-dependent shapes (a null that
/// becomes <c>IS NULL</c>, the length of an <c>IN</c> list) get their own plan. Non-lambda arguments in the chain
/// (<c>Take(10)</c>) must not depend on the arguments.
/// </summary>
/// <typeparam name="T">Entity type.</typeparam>
/// <typeparam name="TArgs">Argument type.</typeparam>
public sealed class CompiledQuery<T, TArgs>
{
    private const int MaxVariants = 8;
    private readonly Expression<Func<QueryBuilder<T>, TArgs, QueryBuilder<T>>> _query;
    // Plans are kept per root database, so the short-lived views of it (a transaction's Db, ReadFrom, ForTenant) reuse them
    // instead of planning (and compiling the argument readers) again for every view.
    private readonly ConditionalWeakTable<Database, RootPlans> _plans = new();

    /// <summary>
    /// What a plan depends on besides the root database: the tenant (tenant filters bake it into the SQL parameters), the user
    /// filters, the view's read preference (the chain's own is stored relative to it) and whether there is a transaction
    /// (locking reads are only planned inside one).
    /// </summary>
    private readonly record struct PlanKey(CompiledTerminal Terminal, object? Tenant, object Filters, CL.Data.Routing.ReadPreference? ReadFrom, bool InTransaction);

    // A long-lived database can serve arbitrarily many tenants. Evict whole view keys in insertion order.
    private sealed class RootPlans
    {
        internal readonly ConcurrentDictionary<PlanKey, Variant[]> Entries = new();
        private readonly Queue<PlanKey> _order = new();
        private readonly Lock _gate = new();

        internal void Add(PlanKey key, Variant variant)
        {
            lock (_gate)
            {
                if (Entries.TryGetValue(key, out var variants))
                {
                    if (variants.Length < MaxVariants) Entries[key] = [.. variants, variant];
                    return;
                }
                if (_order.Count == MaxViewKeys) Entries.TryRemove(_order.Dequeue(), out _);
                _order.Enqueue(key);
                Entries[key] = [variant];
            }
        }
    }

    internal const int MaxViewKeys = 256;
    internal int CachedViews(Database db) => _plans.TryGetValue(db.Root, out var cache) ? cache.Entries.Count : 0;

    internal CompiledQuery(Expression<Func<QueryBuilder<T>, TArgs, QueryBuilder<T>>> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _query = query;
    }

    /// <summary>Every matching row.</summary>
    public async ValueTask<Result<List<T>>> ToListAsync(Database db, TArgs args, CancellationToken ct = default)
    {
        var variant = Plan(db, CompiledTerminal.List, args, out var spec);
        if (variant.IsFailure) return variant.Error!;
        var v = variant.Value!;
        return await v.On(db).QuerySpecAsync(spec, false, v.Accessor, v.Table, v.Tags, ct, v.Cache, v.CacheStatement, columnOrder: v.ColumnOrder).ConfigureAwait(false);
    }

    /// <summary>The first matching row, or null.</summary>
    public async ValueTask<Result<T?>> FirstOrDefaultAsync(Database db, TArgs args, CancellationToken ct = default)
    {
        var variant = Plan(db, CompiledTerminal.First, args, out var spec);
        if (variant.IsFailure) return variant.Error!;
        var v = variant.Value!;
        return await v.On(db).QueryFirstSpecAsync(spec, v.Accessor, v.Table, v.Tags, ct, v.Cache, v.CacheStatement, columnOrder: v.ColumnOrder)
            .ConfigureAwait(false);
    }

    /// <summary>Number of matching rows.</summary>
    public async ValueTask<Result<long>> CountAsync(Database db, TArgs args, CancellationToken ct = default)
    {
        var variant = Plan(db, CompiledTerminal.Count, args, out var spec);
        if (variant.IsFailure) return variant.Error!;
        var v = variant.Value!;
        var count = await v.On(db).ScalarSpecAsync<long?>(spec, v.Table, v.Tags, ct, v.Cache, v.CacheStatement).ConfigureAwait(false);
        return count.IsSuccess ? Result<long>.Success(count.Value ?? 0) : count.Error!;
    }

    /// <summary>True when any row matches.</summary>
    public async ValueTask<Result<bool>> AnyAsync(Database db, TArgs args, CancellationToken ct = default)
    {
        var variant = Plan(db, CompiledTerminal.Any, args, out var spec);
        if (variant.IsFailure) return variant.Error!;
        var v = variant.Value!;
        var rows = await v.On(db).QuerySpecAsync<long>(spec, false, null, v.Table, v.Tags, ct, v.Cache, v.CacheStatement).ConfigureAwait(false);
        return rows.IsSuccess ? Result<bool>.Success(rows.Value!.Count > 0) : rows.Error!;
    }

    // ── Planning ────────────────────────────────────────────────────────────

    /// <summary>
    /// One planned shape: rendered SQL, how each of its parameters is computed from the arguments, and the chain's
    /// <c>WithCache</c> policy and <c>ReadFrom</c> preference.
    /// </summary>
    private sealed record Variant(CompiledRoots? Roots, string Sql, ParameterSource[] Parameters, IEntityAccessor<T> Accessor, string Table, string[] Tags)
    {
        // Unique across entity and argument types. Each variant belongs to one root database, terminal,
        // tenant/filter view, compiled policy and set of fixed parameter values.
        public long Identity { get; } = CompiledCacheParameters.NextIdentity();
        public bool CanDefer { get; init; }
        public CL.Data.Caching.CachePolicy? Cache { get; init; }
        /// <summary>The SQL's hash for the result-cache key, computed once for the shape.</summary>
        public CL.Data.Caching.SqlKey Key { get; } = CL.Data.Caching.SqlKey.Of(Sql);
        public SelectStatement? CacheStatement { get; init; }
        public CL.Data.Routing.ReadPreference? ReadFrom { get; init; }

        /// <summary>True when the SQL selects every mapped column in order, so rows are read by position.</summary>
        public bool ColumnOrder { get; init; }

        /// <summary><paramref name="db"/>, or its view with the chain's read preference.</summary>
        public Database On(Database db) => ReadFrom is { } preference && db.ReadPreferenceOverride != preference ? db.ReadFrom(preference) : db;
    }

    /// <summary>A rendered parameter: fixed (standing filters, literals) or computed from an argument root.</summary>
    private readonly record struct ParameterSource(SqlParameterValue? Fixed, int Root, Func<object?, SqlParameterValue>? Binder);

    private Result<Variant> Plan(Database db, CompiledTerminal terminal, TArgs args, out CommandSpec spec)
    {
        ArgumentNullException.ThrowIfNull(db);
        spec = default;
        var plans = _plans.GetValue(db.Root, static _ => new RootPlans());
        var key = new PlanKey(terminal, db.CurrentTenant, db.Options.Filters, db.ReadPreferenceOverride, db.Transaction is not null);
        object?[] slots = [args];

        if (plans.Entries.TryGetValue(key, out var variants))
        {
            foreach (var candidate in variants)
            {
                if (candidate.Roots is null || !candidate.Roots.TryEvaluate(slots, out var values)) continue;
                spec = Bind(candidate, values);
                return candidate;
            }
        }

        var built = Build(db, terminal, args);
        if (built.IsFailure) return built.Error!;
        var variant = built.Value!;
        if (variant.Roots is not null)
        {
            plans.Add(key, variant);
            if (!variant.Roots.TryEvaluate(slots, out var values))
                return DataErrors.TranslationFailed("A compiled query's arguments could not be evaluated.", typeof(T).Name);
            spec = Bind(variant, values);
        }
        else
        {
            spec = new CommandSpec(variant.Sql, variant.Parameters.Select(p => p.Fixed!).ToArray()) { Key = variant.Key };   // planned for this call only
        }
        return variant;
    }

    private static CommandSpec Bind(Variant variant, object?[] values)
    {
        if (variant.CanDefer && Array.TrueForAll(values, CompiledCacheParameters.IsScalar))
            return new CommandSpec(variant.Sql, new DeferredParameters(variant, values)) { Key = variant.Key };
        return new CommandSpec(variant.Sql, BindValues(variant, values)) { Key = variant.Key };
    }

    private sealed class DeferredParameters(Variant variant, object?[] values) : CompiledCacheParameters
    {
        private SqlParameterValue[]? _bound;
        protected override SqlParameterValue[] Bound => _bound ??= BindValues(variant, values);
        public override void WriteKey(ref CacheKeyWriter writer)
        {
            writer.WriteUInt128((UInt128)variant.Identity);
            foreach (var value in values) writer.WriteObject(value, 0);
        }
    }

    private static SqlParameterValue[] BindValues(Variant variant, object?[] values)
    {
        var parameters = new SqlParameterValue[variant.Parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var source = variant.Parameters[i];
            parameters[i] = source.Fixed ?? source.Binder!(values[source.Root]);
        }
        return parameters;
    }

    private Result<Variant> Build(Database db, CompiledTerminal terminal, TArgs args)
    {
        QueryBuilder<T> builder;
        try
        {
            builder = (QueryBuilder<T>)Apply(_query.Body, new QueryBuilder<T>(db))!;
        }
        catch (NotSupportedException ex)
        {
            return DataErrors.Unsupported(ex.Message);
        }

        var recorder = new PlanRecorder { Arguments = (_query.Parameters[1], args) };
        Result<(SelectStatement Select, IEntityAccessor<T> Accessor, string Table)> plan;
        var previous = SqlTranslator.Compiling;
        SqlTranslator.Compiling = recorder;
        try
        {
            plan = builder.PlanTerminal(terminal);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return DataErrors.TranslationFailed($"Planning the compiled query failed: {ex.GetType().Name}.", ex.Message);
        }
        finally
        {
            SqlTranslator.Compiling = previous;
        }
        if (plan.IsFailure) return plan.Error!;

        var (select, accessor, table) = plan.Value!;
        var rendered = db.Render(select);
        if (rendered.IsFailure) return rendered.Error!;

        var roots = recorder.IsUncacheable ? null : recorder.CompileRoots([]);
        var bySlot = new Dictionary<SqlParameterValue, (int Root, Func<object?, SqlParameterValue> Binder)>(ReferenceEqualityComparer.Instance);
        if (roots is not null)
            foreach (var (parameter, slot) in roots.Slots) bySlot[parameter.Value] = slot;

        var sources = rendered.Value!.Parameters
            .Select(p => roots is not null && bySlot.TryGetValue(p, out var slot) ? new ParameterSource(null, slot.Root, slot.Binder) : new ParameterSource(p, -1, null))
            .ToArray();
        return new Variant(roots, rendered.Value.Text, sources, accessor, table, DataTags.TableOnly(table))
        {
            CanDefer = builder.CachePolicy is { KeyStrategy: CacheKeyStrategy.CompiledArguments, Tags.Count: 0 }
                && roots is { ScalarRoots: true } && sources.All(p => p.Fixed is null || CompiledCacheParameters.IsScalar(p.Fixed.BoxedValue)),
            Cache = builder.CachePolicy,
            CacheStatement = builder.CachePolicy is not null ? select : null,
            ColumnOrder = db.SelectsColumnsInOrder(select, accessor.Map),
            ReadFrom = builder.Database.ReadPreferenceOverride is { } preference && preference != db.ReadPreferenceOverride ? preference : null,
        };
    }

    /// <summary>Replays the query chain on <paramref name="start"/>; lambdas are passed on unevaluated, so they keep reading the arguments.</summary>
    private object? Apply(Expression node, object start)
    {
        switch (node)
        {
            case ParameterExpression parameter when parameter == _query.Parameters[0]:
                return start;
            case MethodCallExpression call:
            {
                var instance = call.Object is null ? null : Apply(call.Object, start);
                var arguments = new object?[call.Arguments.Count];
                for (var i = 0; i < arguments.Length; i++)
                    arguments[i] = call.Object is null && i == 0 ? Apply(call.Arguments[0], start) : Argument(call.Arguments[i]);
                try
                {
                    return call.Method.Invoke(instance, arguments);
                }
                catch (TargetInvocationException ex) when (ex.InnerException is not null)
                {
                    throw new NotSupportedException($"'{call.Method.Name}' failed while compiling the query: {ex.InnerException.Message}", ex.InnerException);
                }
            }
            default:
                throw new NotSupportedException($"A compiled query must be a chain of query methods on its first parameter; '{node}' is not.");
        }
    }

    private object? Argument(Expression argument)
    {
        if (argument is UnaryExpression { NodeType: ExpressionType.Quote } quote) return quote.Operand;
        if (ParameterDependency.DependsOn(argument, [_query.Parameters[1]]))
            throw new NotSupportedException($"'{argument}' depends on the compiled query's arguments; only lambdas may read them (use a constant here).");
        return ValueEvaluator.Evaluate(argument);
    }
}

/// <summary>Bind only when the execution pipeline actually requests SQL parameters.</summary>
internal abstract class CompiledCacheParameters : IReadOnlyList<SqlParameterValue>
{
    private static long _identity;
    internal static long NextIdentity() => Interlocked.Increment(ref _identity);
    internal static bool IsScalar(object? value) => value is null or bool or byte or sbyte or short or ushort or int
        or uint or long or ulong or float or double or decimal or char or string or Guid or DateTime or DateTimeOffset
        or DateOnly or TimeOnly or TimeSpan;

    protected abstract SqlParameterValue[] Bound { get; }
    public abstract void WriteKey(ref CacheKeyWriter writer);
    public int Count => Bound.Length;
    public SqlParameterValue this[int index] => Bound[index];
    public IEnumerator<SqlParameterValue> GetEnumerator() => ((IEnumerable<SqlParameterValue>)Bound).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
