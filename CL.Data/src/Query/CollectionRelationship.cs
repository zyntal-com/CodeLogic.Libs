using System.Linq.Expressions;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Sql;
using CL.Data.Writes;
using CodeLogic.Core.Results;

namespace CL.Data.Query;

internal sealed class GraphIdentityMap
{
    private readonly Dictionary<(Type, EntityKey), object> _rows = [];

    internal T Resolve<T>(T row, IEntityAccessor<T> accessor)
    {
        if (row is null || accessor.Map.Key.Columns.Count == 0) return row;
        var key = (typeof(T), accessor.GetKey(row));
        if (_rows.TryGetValue(key, out var existing)) return (T)existing;
        _rows.Add(key, row);
        return row;
    }
}

/// <summary>A relationship that can be loaded explicitly by a query.</summary>
public abstract class EntityRelationship<TParent, TChild>
{
    private protected EntityRelationship() { }
    internal abstract ValueTask<Result<List<TChild>>> LoadAsync(Database db, List<TParent> parents, GraphIdentityMap identities, CancellationToken ct);
}

/// <summary>Explicit mapping from one parent key to a collection of children with the matching foreign key.</summary>
public sealed class CollectionRelationship<TParent, TChild, TKey> : EntityRelationship<TParent, TChild> where TKey : notnull
{
    private readonly Func<TParent, TKey> _parentKey;
    private readonly string _foreignKey;
    private readonly Action<TParent, IReadOnlyList<TChild>> _assign;

    internal bool ExpectSingle { get; init; }
    internal string ForeignKey => _foreignKey;
    internal TKey Key(TParent parent) => _parentKey(parent);

    /// <summary>Defines the parent key, the child's mapped foreign-key property and the collection assignment.</summary>
    public CollectionRelationship(Func<TParent, TKey> parentKey, Expression<Func<TChild, TKey>> foreignKey,
        Action<TParent, IReadOnlyList<TChild>> assign)
    {
        ArgumentNullException.ThrowIfNull(foreignKey);
        _parentKey = parentKey ?? throw new ArgumentNullException(nameof(parentKey));
        _assign = assign ?? throw new ArgumentNullException(nameof(assign));
        _foreignKey = foreignKey.Body is MemberExpression member && member.Expression == foreignKey.Parameters[0]
            ? member.Member.Name : throw new ArgumentException("Select a mapped foreign-key property.", nameof(foreignKey));
    }

    internal override async ValueTask<Result<List<TChild>>> LoadAsync(Database db, List<TParent> parents, GraphIdentityMap identities, CancellationToken ct)
    {
        var children = new List<TChild>();
        if (parents.Count == 0) return children;
        var plan = db.Query<TChild>().PlanSelect();
        if (plan.IsFailure) return plan.Error!;
        var (select, accessor, table) = plan.Value;
        if (accessor.Map.FindProperty(_foreignKey) is not { } foreignKey)
            return DataErrors.Validation($"Foreign key '{_foreignKey}' is not mapped on '{typeof(TChild).Name}'.");
        var rendered = db.Render(select);
        if (rendered.IsFailure) return rendered.Error!;
        var available = db.Provider.Capabilities.ParameterLimit - rendered.Value!.Parameters.Count;
        if (available < 1) return DataErrors.Validation("Child query filters consume the provider parameter limit.");
        var operand = new ColumnExpr(accessor.Map.GetNames(db.NamingPolicy).Of(foreignKey), select.From.Alias);
        var keys = parents.Select(_parentKey).Where(k => k is not null).Distinct();
        foreach (var batch in keys.Chunk(Math.Min(available, db.Config.MaxBatchSize)))
        {
            var parameters = batch.Select(k => (SqlExpr)new ParameterExpr(SqlParameterValue.ForColumn(k, foreignKey))).ToArray();
            var filtered = select with { Where = ReadPlanner.And(select.Where, new InListExpr(operand, parameters)) };
            var result = await db.QueryAsync(filtered, accessor, table, DataTags.TableOnly(table), ct).ConfigureAwait(false);
            if (result.IsFailure) return result.Error!;
            foreach (var child in result.Value!) children.Add(identities.Resolve(child, accessor));
        }
        var byParent = children.ToLookup(child => (TKey)accessor.GetValue(child, foreignKey.Ordinal)!);
        if (ExpectSingle && byParent.Any(group => group.Skip(1).Any()))
            return DataErrors.Validation($"Reference target property '{_foreignKey}' matched multiple rows.");
        foreach (var parent in parents) _assign(parent, byParent[_parentKey(parent)].ToArray());
        return children;
    }
}

/// <summary>A reference navigation from a foreign key to a unique related key. Shared keys resolve to one instance per load.</summary>
public sealed class ReferenceRelationship<TParent, TRelated, TKey> : EntityRelationship<TParent, TRelated>
    where TKey : notnull where TRelated : class
{
    private readonly CollectionRelationship<TParent, TRelated, TKey> _loader;

    /// <summary>Defines the source foreign key, unique target property, and assignment (null for a missing related row).</summary>
    public ReferenceRelationship(Func<TParent, TKey> foreignKey, Expression<Func<TRelated, TKey>> targetKey,
        Action<TParent, TRelated?> assign)
    {
        ArgumentNullException.ThrowIfNull(assign);
        _loader = new(foreignKey, targetKey, (row, matches) => assign(row, matches.SingleOrDefault())) { ExpectSingle = true };
    }

    internal override ValueTask<Result<List<TRelated>>> LoadAsync(Database db, List<TParent> parents, GraphIdentityMap identities, CancellationToken ct) =>
        _loader.LoadAsync(db, parents, identities, ct);
}

/// <summary>A root query with explicitly loaded relationships. Each level loads related rows in batches.</summary>
public sealed class IncludedQuery<TRoot, TRelated>
{
    private readonly Database _db;
    private readonly Func<GraphIdentityMap, CancellationToken, ValueTask<Result<(List<TRoot> Roots, List<TRelated> Related)>>> _load;

    internal IncludedQuery(Database db, Func<GraphIdentityMap, CancellationToken, ValueTask<Result<(List<TRoot>, List<TRelated>)>>> load)
    {
        _db = db;
        _load = load;
    }

    /// <summary>Loads another collection on the children from the previous level.</summary>
    public IncludedQuery<TRoot, TNext> ThenInclude<TNext>(EntityRelationship<TRelated, TNext> relationship)
    {
        ArgumentNullException.ThrowIfNull(relationship);
        return new(_db, async (identities, ct) =>
        {
            var previous = await _load(identities, ct).ConfigureAwait(false);
            if (previous.IsFailure) return previous.Error!;
            var next = await relationship.LoadAsync(_db, previous.Value.Related, identities, ct).ConfigureAwait(false);
            if (next.IsFailure) return next.Error!;
            return (previous.Value.Roots, next.Value!);
        });
    }

    /// <summary>Loads the root page and its declared relationships.</summary>
    public async ValueTask<Result<List<TRoot>>> ToListAsync(CancellationToken ct = default)
    {
        var result = await _load(new GraphIdentityMap(), ct).ConfigureAwait(false);
        if (result.IsFailure) return result.Error!;
        return result.Value.Roots;
    }
}
