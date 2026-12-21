using System.Linq.Expressions;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Sql;
using CL.Data.Writes;
using CodeLogic.Core.Results;

namespace CL.Data.Query;

/// <summary>Resolves repeated rows to one instance per mapped type and key during a single include query.</summary>
internal sealed class GraphIdentityMap
{
    private readonly Dictionary<(Type, EntityKey), object> _rows = [];

    /// <summary>A map for one include execution; with a <paramref name="tracker"/> rows resolve to its tracked instances.</summary>
    internal GraphIdentityMap(DataUnitOfWork? tracker = null) => Tracker = tracker;

    /// <summary>The unit of work the loaded rows join, or null for an untracked read.</summary>
    internal DataUnitOfWork? Tracker { get; }

    /// <summary>Returns the first instance seen for the key, or the supplied row for a keyless mapping.</summary>
    internal T Resolve<T>(T row, IEntityAccessor<T> accessor)
    {
        if (row is null || accessor.Map.Key.Columns.Count == 0) return row;
        if (Tracker is not null) return Tracker.Resolve(row, accessor);
        var key = (typeof(T), accessor.GetKey(row));
        if (_rows.TryGetValue(key, out var existing)) return (T)existing;
        _rows.Add(key, row);
        return row;
    }
}

/// <summary>What a unit of work does with a child that was removed from a tracked collection navigation.</summary>
public enum OrphanAction
{
    /// <summary>Delete the child row at the next save (the default), and delete the children of a removed parent with it.</summary>
    Delete,

    /// <summary>Leave the child row as it is: only removing it from the list changes nothing in the database.</summary>
    Keep,
}

/// <summary>A relationship that can be loaded explicitly by a query.</summary>
public abstract class EntityRelationship<TParent, TChild>
{
    /// <summary>Restricts relationship implementations to the built-in loaders.</summary>
    private protected EntityRelationship() { }
    /// <summary>Loads the next relationship level and assigns the matched rows to the supplied parents.</summary>
    internal abstract ValueTask<Result<List<TChild>>> LoadAsync(Database db, List<TParent> parents, GraphIdentityMap identities, CancellationToken ct);
}

/// <summary>Explicit mapping from one parent key to a collection of children with the matching foreign key.</summary>
public sealed class CollectionRelationship<TParent, TChild, TKey> : EntityRelationship<TParent, TChild> where TKey : notnull
{
    private readonly Func<TParent, TKey> _parentKey;
    private readonly string _foreignKey;
    private readonly Action<TParent, IReadOnlyList<TChild>> _assign;
    private Func<QueryBuilder<TChild>, QueryBuilder<TChild>>? _shape;

    /// <summary>The collection property, for relationships declared with <c>NavigationMapping.HasMany</c>.
    /// A unit of work compares it with what an include loaded.</summary>
    internal Func<TParent, IEnumerable<TChild>?>? Navigation { get; init; }

    /// <summary>Hands a loaded collection to a unit of work (set with <see cref="Navigation"/>, where the types are classes).</summary>
    internal Action<DataUnitOfWork, CollectionRelationship<TParent, TChild, TKey>, TParent, IReadOnlyList<TChild>>? Track { get; init; }

    /// <summary>The declared relationship this one was shaped from (filtered and ordered copies share it).</summary>
    internal object Identity { get; private init; }

    /// <summary>What a unit of work does with a child removed from the tracked collection.</summary>
    internal OrphanAction Orphans { get; private set; } = OrphanAction.Delete;

    /// <summary>
    /// This relationship with <paramref name="action"/> for children removed from a collection that a unit of work tracks
    /// (loaded by <c>work.Query&lt;T&gt;().Include(...)</c>). The default is <see cref="OrphanAction.Delete"/>.
    /// </summary>
    public CollectionRelationship<TParent, TChild, TKey> OnOrphan(OrphanAction action)
    {
        var copy = (CollectionRelationship<TParent, TChild, TKey>)MemberwiseClone();
        copy.Orphans = action;
        return copy;
    }

    /// <summary>
    /// This relationship loading only the children that meet <paramref name="predicate"/> (it runs in the database):
    /// <c>Orders.Lines.Where(l =&gt; !l.Cancelled)</c>. Parents without such children get an empty list.
    /// </summary>
    public CollectionRelationship<TParent, TChild, TKey> Where(Expression<Func<TChild, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Shaped(query => query.Where(predicate));
    }

    /// <summary>This relationship with each parent's children sorted by <paramref name="key"/>.</summary>
    public CollectionRelationship<TParent, TChild, TKey> OrderBy<TValue>(Expression<Func<TChild, TValue>> key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Shaped(query => query.OrderBy(key));
    }

    /// <summary>This relationship with each parent's children sorted by <paramref name="key"/>, highest first.</summary>
    public CollectionRelationship<TParent, TChild, TKey> OrderByDescending<TValue>(Expression<Func<TChild, TValue>> key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Shaped(query => query.OrderByDescending(key));
    }

    private CollectionRelationship<TParent, TChild, TKey> Shaped(Func<QueryBuilder<TChild>, QueryBuilder<TChild>> step)
    {
        var copy = (CollectionRelationship<TParent, TChild, TKey>)MemberwiseClone();   // the declared relationship stays as it is
        var before = _shape;
        copy._shape = before is null ? step : query => step(before(query));
        return copy;
    }

    /// <summary>Requires each key to identify at most one related row when loading a reference.</summary>
    internal bool ExpectSingle { get; init; }
    /// <summary>Mapped property name used to bind child foreign-key values.</summary>
    internal string ForeignKey => _foreignKey;
    /// <summary>Obtains the relationship key from its parent instance.</summary>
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
        Identity = this;
    }

    /// <inheritdoc />
    internal override async ValueTask<Result<List<TChild>>> LoadAsync(Database db, List<TParent> parents, GraphIdentityMap identities, CancellationToken ct)
    {
        var children = new List<TChild>();
        if (parents.Count == 0) return children;
        var plan = (_shape is null ? db.Query<TChild>() : _shape(db.Query<TChild>())).PlanSelect();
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
        foreach (var parent in parents)
        {
            // Children added to or taken out of a tracked collection and not saved yet stay as they are.
            if (Track is not null && parent is not null && identities.Tracker?.HasUnsavedCollection(parent, Identity) == true) continue;
            var matched = byParent[_parentKey(parent)].ToArray();
            _assign(parent, matched);
            if (identities.Tracker is { } tracker && Track is not null && parent is not null)
                Track(tracker, this, parent, matched);
        }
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

    /// <inheritdoc />
    internal override ValueTask<Result<List<TRelated>>> LoadAsync(Database db, List<TParent> parents, GraphIdentityMap identities, CancellationToken ct) =>
        _loader.LoadAsync(db, parents, identities, ct);
}

/// <summary>A root query with explicitly loaded relationships. Each level loads related rows in batches.</summary>
public sealed class IncludedQuery<TRoot, TRelated>
{
    private readonly Database _db;
    private readonly DataUnitOfWork? _tracker;
    private readonly Func<GraphIdentityMap, CancellationToken, ValueTask<Result<(List<TRoot> Roots, List<TRelated> Related)>>> _load;

    /// <summary>Stores the root query and the relationship-loading steps to run at materialization.</summary>
    internal IncludedQuery(Database db, DataUnitOfWork? tracker,
        Func<GraphIdentityMap, CancellationToken, ValueTask<Result<(List<TRoot>, List<TRelated>)>>> load)
    {
        _db = db;
        _tracker = tracker;
        _load = load;
    }

    /// <summary>Loads another collection on the children from the previous level.</summary>
    public IncludedQuery<TRoot, TNext> ThenInclude<TNext>(EntityRelationship<TRelated, TNext> relationship)
    {
        ArgumentNullException.ThrowIfNull(relationship);
        return new(_db, _tracker, async (identities, ct) =>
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
        var result = await _load(new GraphIdentityMap(_tracker), ct).ConfigureAwait(false);
        if (result.IsFailure) return result.Error!;
        return result.Value.Roots;
    }
}
