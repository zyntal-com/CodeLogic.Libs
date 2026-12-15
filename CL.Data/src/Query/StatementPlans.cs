using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using CL.Data.Caching;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Sql;
using CL.Data.Translation;

namespace CL.Data.Query;

/// <summary>Where a parameter of a planned statement gets its value on each call.</summary>
internal enum PlanParameterKind : byte
{
    /// <summary>The same value on every call (literals, the row limit of a first-row read).</summary>
    Fixed,
    /// <summary>Computed from a captured value (a root of the plan).</summary>
    Root,
    /// <summary>The query's <c>Take</c>.</summary>
    Take,
    /// <summary>The query's <c>Skip</c>.</summary>
    Skip,
    /// <summary>The current tenant.</summary>
    Tenant,
}

/// <summary>One parameter of a planned statement, in the order the SQL names them.</summary>
internal readonly record struct PlanParameter(PlanParameterKind Kind, SqlParameterValue? Fixed, int Root, Func<object?, SqlParameterValue>? Binder);

/// <summary>
/// The rendered SQL of one query shape and how its parameters are computed from the values the query captured: what a
/// compiled query keeps, for an ordinary <c>db.Query&lt;T&gt;()</c> chain. A later call of the same shape reads its
/// captured values and binds them; nothing is translated, assembled or rendered again.
/// </summary>
internal sealed class StatementPlan(string sql, PlanParameter[] parameters, CompiledRoots roots)
{
    public string Sql { get; } = sql;
    public SqlKey Key { get; } = SqlKey.Of(sql);
    public CompiledRoots Roots { get; } = roots;

    // What the SQL depends on besides the shape: checked on every use.
    public required EntityMap Map { get; init; }
    public required object? Tenant { get; init; }
    public required object Filters { get; init; }
    /// <summary>
    /// The tenant column when the plan serves every tenant (each call binds its own). Null when the plan is only for
    /// <see cref="Tenant"/>: a registered filter may have read the tenant into a fixed value.
    /// </summary>
    public required ColumnMap? AnyTenant { get; init; }

    // What running it needs.
    public required object Accessor { get; init; }
    public required string Table { get; init; }
    public required string[] Tags { get; init; }
    public required bool ColumnOrder { get; init; }
    /// <summary>The statement as first built: only its tables are read from it (cache tags).</summary>
    public required SelectStatement Statement { get; init; }

    /// <summary>True when this plan was made for the same mapping, tenant and standing filters.</summary>
    public bool Fits(EntityMap map, object? tenant, object filters) =>
        ReferenceEquals(Map, map) && ReferenceEquals(Filters, filters) && (AnyTenant is not null ? tenant is not null : Equals(Tenant, tenant));

    /// <summary>The command for one call: the planned SQL with this call's values.</summary>
    public CommandSpec Bind(object?[] rootValues, int? take, int? skip, object? tenant)
    {
        var bound = parameters.Length == 0 ? [] : new SqlParameterValue[parameters.Length];
        for (var i = 0; i < bound.Length; i++)
        {
            ref readonly var parameter = ref parameters[i];
            bound[i] = parameter.Kind switch
            {
                PlanParameterKind.Fixed => parameter.Fixed!,
                PlanParameterKind.Root => parameter.Binder!(rootValues[parameter.Root]),
                PlanParameterKind.Tenant => SqlParameterValue.ForColumn(tenant, AnyTenant),
                PlanParameterKind.Take => SqlParameterValue.Of((long)take!.Value),
                _ => SqlParameterValue.Of((long)skip!.Value),
            };
        }
        return new CommandSpec(Sql, bound) { Key = Key };
    }
}

/// <summary>The statement plans of one database (shared by its views: transactions, tenants, read preferences).</summary>
internal sealed class StatementPlanCache
{
    /// <summary>Most plans kept for one shape (they differ in guards: a null that became IS NULL, the length of an IN list).</summary>
    public const int MaxVariants = 8;

    private static readonly ConditionalWeakTable<Database, StatementPlanCache> Caches = new();
    private static readonly StatementPlan[] Unplannable = [];

    private readonly ConcurrentDictionary<UInt128, StatementPlan[]> _plans = new();

    /// <summary>Tests: queries started on this thread build their statement the ordinary way.</summary>
    [ThreadStatic] internal static bool Bypass;

    /// <summary>Tests: how many queries started on this thread ran from an existing plan.</summary>
    [ThreadStatic] internal static int Reused;

    /// <summary>Shapes seen (planned or known not to be plannable).</summary>
    public int Count => _plans.Count;

    public static StatementPlanCache For(Database root) => Caches.GetValue(root, static _ => new StatementPlanCache());

    /// <summary>The plans of a shape. An empty array means the shape cannot be planned and need not be tried again.</summary>
    public bool TryGet(UInt128 shape, out StatementPlan[] plans) => _plans.TryGetValue(shape, out plans!);

    public void Add(UInt128 shape, StatementPlan plan)
    {
        if (_plans.Count >= QueryPlanCache.Capacity && !_plans.ContainsKey(shape)) return;
        _plans.AddOrUpdate(shape, [plan], (_, existing) => existing.Length is 0 or >= MaxVariants ? existing : [.. existing, plan]);
    }

    /// <summary>Remembers that a shape depends on its values in a way no plan can describe.</summary>
    public void MarkUnplannable(UInt128 shape)
    {
        if (_plans.Count < QueryPlanCache.Capacity || _plans.ContainsKey(shape)) _plans[shape] = Unplannable;
    }
}
