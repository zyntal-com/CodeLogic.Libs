using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.Query;
using CodeLogic.Core.Results;

namespace CL.Data.Execution;

/// <summary>A short-lived, single-caller tracking scope. Repository operations on the original database stay immediate.</summary>
public sealed class DataUnitOfWork
{
    private readonly Database _db;
    private readonly object? _tenant;
    private readonly Dictionary<(Type, EntityKey), object> _identities = [];
    private readonly Dictionary<object, Entry> _entries = new(ReferenceEqualityComparer.Instance);
    private readonly List<Entry> _order = [];
    private readonly List<Link> _links = [];
    private bool _requiresReconciliation;

    internal DataUnitOfWork(Database db)
    {
        _tenant = db.CurrentTenant;
        _db = _tenant is null ? db : db.ForTenant(_tenant);
    }

    /// <summary>Starts tracking an existing row, returning the instance already tracked for that key when present.</summary>
    public Result<T> Attach<T>(T entity) where T : class => Track(entity, added: false);

    /// <summary>Schedules an insert. Use Relate to propagate a generated key to a dependent row.</summary>
    public Result<T> Add<T>(T entity) where T : class => Track(entity, added: true);

    /// <summary>Schedules a new graph reachable through registered HasMany navigations. Every row must be new to the scope.</summary>
    public Result<T> AddGraph<T>(T root) where T : class
    {
        ArgumentNullException.ThrowIfNull(root);
        if (_requiresReconciliation) return Reconcile();
        var staged = new DataUnitOfWork(_db);
        var visited = staged.VisitNewGraph(root);
        if (visited.IsFailure) return visited.Error!;
        if (staged._order.Any(e => _entries.ContainsKey(e.Entity)))
            return DataErrors.Validation("The new graph contains a row already tracked in this scope.");
        var planned = staged.PlanWrites();
        if (planned.IsFailure) return planned.Error!;
        foreach (var entry in staged._order) _entries.Add(entry.Entity, entry);
        _order.AddRange(staged._order);
        _links.AddRange(staged._links);
        return root;
    }

    internal Result VisitNewGraph<T>(T row) where T : class
    {
        if (_entries.ContainsKey(row)) return Result.Success();
        var tracked = Add(row);
        if (tracked.IsFailure) return tracked.Error!;
        if (NavigationMapping.GraphNavigations.TryGetValue(typeof(T), out var navigations))
            foreach (var visit in navigations)
            {
                var visited = visit(this, row);
                if (visited.IsFailure) return visited;
            }
        return Result.Success();
    }

    private Result<T> Track<T>(T entity, bool added) where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (_requiresReconciliation) return Reconcile();
        if (_entries.ContainsKey(entity)) return entity;
        var mapping = EntityAccessorRegistry.Get<T>();
        if (mapping.IsFailure) return mapping.Error!;
        var accessor = mapping.Value!;
        if (accessor.Map.Key.IsEmpty) return DataErrors.NoPrimaryKey(typeof(T).Name);
        var key = accessor.GetKey(entity);
        var remember = !added;
        if (remember && _identities.TryGetValue((typeof(T), key), out var existing))
        {
            return (T)existing;
        }
        var entry = new TypedEntry<T>(entity, accessor, added ? EntryState.Added : EntryState.Attached);
        _entries.Add(entity, entry);
        _order.Add(entry);
        if (remember) _identities.Add((typeof(T), key), entity);
        return entity;
    }

    /// <summary>Loads a query through this scope and resolves repeated keys to the same instance.</summary>
    public async ValueTask<Result<List<T>>> LoadAsync<T>(Func<QueryBuilder<T>, QueryBuilder<T>> query,
        CancellationToken ct = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(query);
        if (_requiresReconciliation) return Reconcile();
        var source = query(_db.Query<T>());
        if (!ReferenceEquals(source.Database.Root, _db.Root) || !Equals(source.Database.CurrentTenant, _tenant) ||
            !ReferenceEquals(source.Database.Transaction, _db.Transaction))
            return DataErrors.Validation("Tracked queries must use the same database, tenant and transaction.");
        var rows = await source.ToListAsync(ct).ConfigureAwait(false);
        if (rows.IsFailure) return rows.Error!;
        var tracked = new List<T>(rows.Value!.Count);
        foreach (var row in rows.Value)
        {
            var attached = Attach(row);
            if (attached.IsFailure) return attached.Error!;
            tracked.Add(attached.Value!);
        }
        return tracked;
    }

    /// <summary>Schedules a repository delete, or cancels an insert when the row was just added.</summary>
    public Result Remove<T>(T entity) where T : class
    {
        var attached = Attach(entity);
        if (attached.IsFailure) return attached.Error!;
        var entry = _entries[attached.Value!];
        if (entry.State == EntryState.Added) Forget(entry);
        else entry.State = EntryState.Removed;
        return Result.Success();
    }

    /// <summary>Links two tracked objects. The parent's key is copied to the child inside the transaction
    /// after a generated parent key becomes available. Linked deletes run child first.</summary>
    public Result Relate<TParent, TChild, TKey>(TParent parent, TChild child, CollectionRelationship<TParent, TChild, TKey> relationship)
        where TParent : class where TChild : class where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(relationship);
        if (_requiresReconciliation) return Reconcile();
        if (!_entries.TryGetValue(parent, out var principal) || !_entries.TryGetValue(child, out var dependent))
            return DataErrors.Validation("Add or attach both entities before linking them.");
        var map = EntityAccessorRegistry.Get<TChild>();
        if (map.IsFailure) return map.Error!;
        var accessor = map.Value!;
        if (accessor.Map.FindProperty(relationship.ForeignKey) is not { } fk)
            return DataErrors.Validation("The related foreign key is not mapped.");
        if (fk.Has(ColumnRoles.Key) && dependent.State != EntryState.Added &&
            !Equals(accessor.GetValue(child, fk.Ordinal), relationship.Key(parent)))
            return DataErrors.Validation("Linking an existing row cannot change its primary key.");
        _links.RemoveAll(l => l.Dependent == dependent && l.Property == fk.Ordinal);
        _links.Add(new(principal, dependent, fk.Ordinal,
            () => !Equals(accessor.GetValue(child, fk.Ordinal), relationship.Key(parent)),
            () =>
            {
                var previous = accessor.GetValue(child, fk.Ordinal);
                accessor.SetValue(child, fk.Ordinal, relationship.Key(parent));
                return () => accessor.SetValue(child, fk.Ordinal, previous);
            }));
        return Result.Success();
    }

    private sealed record Link(Entry Principal, Entry Dependent, int Property, Func<bool> NeedsFixup, Func<Action> Fixup);

    /// <summary>Persists pending entries in dependency order inside one transaction. Snapshots advance after commit.</summary>
    public async ValueTask<Result<int>> SaveChangesAsync(CancellationToken ct = default)
    {
        if (_requiresReconciliation) return Reconcile();
        if (!Equals(_tenant, _db.CurrentTenant)) return DataErrors.Validation("The tenant changed during this tracking scope.");
        var planned = PlanWrites();
        if (planned.IsFailure) return planned.Error!;
        var pending = planned.Value!;
        if (pending.Count == 0) return 0;
        foreach (var entry in pending)
            if (entry.KeyChanged)
                return DataErrors.Validation("The key of a tracked entity cannot be changed.");
        var started = await _db.BeginTransactionAsync(ct: ct).ConfigureAwait(false);
        if (started.IsFailure) return started.Error!;
        var tx = started.Value!;
        await using var lifetime = tx.ConfigureAwait(false);
        var restore = new Stack<Action>();
        try
        {
            foreach (var entry in pending)
            {
                restore.Push(entry.BeforeWrite());
                if (entry.State != EntryState.Removed)
                    foreach (var link in _links.Where(l => l.Dependent == entry && l.NeedsFixup()))
                        restore.Push(link.Fixup());
                var written = await entry.WriteAsync(tx.Db, ct).ConfigureAwait(false);
                if (written.IsFailure) return written.Error!;
            }
            _requiresReconciliation = true;
            var committed = await tx.CommitAsync(ct).ConfigureAwait(false);
            if (committed.IsFailure) return committed.Error!;
            foreach (var entry in pending)
            {
                if (entry.State == EntryState.Removed) Forget(entry);
                else
                {
                    entry.Accept();
                    _identities[(entry.MappedType, entry.Key)] = entry.Entity;
                }
            }
            restore.Clear();
            _requiresReconciliation = false;
            return pending.Count;
        }
        finally
        {
            if (!_requiresReconciliation)
                while (restore.TryPop(out var undo)) undo();
        }
    }

    private Result<List<Entry>> PlanWrites()
    {
        var pending = _order.Where(e => e.HasChanges || _links.Any(l => l.Dependent == e && l.NeedsFixup())).ToList();
        var ordered = new List<Entry>(pending.Count);
        if (_links.Count == 0) return pending;
        if (_links.Any(l => l.Principal.State == EntryState.Removed && l.Dependent.State != EntryState.Removed))
            return DataErrors.Validation("A tracked dependent still references a removed principal.");
        while (pending.Count > 0)
        {
            var ready = pending.FindIndex(e => !_links.Any(l =>
                (e.State == EntryState.Removed && l.Principal == e && pending.Contains(l.Dependent)) ||
                (e.State != EntryState.Removed && l.Dependent == e && pending.Contains(l.Principal))));
            if (ready < 0) return DataErrors.Validation("The tracked writes contain a dependency cycle.");
            ordered.Add(pending[ready]);
            pending.RemoveAt(ready);
        }
        return ordered;
    }

    private void Forget(Entry entry)
    {
        _order.Remove(entry);
        _links.RemoveAll(l => l.Principal == entry || l.Dependent == entry);
        _entries.Remove(entry.Entity);
        if (_identities.TryGetValue((entry.MappedType, entry.Key), out var owner) && ReferenceEquals(owner, entry.Entity))
            _identities.Remove((entry.MappedType, entry.Key));
    }

    private static Error Reconcile() => DataErrors.Validation("Reconcile the commit outcome and start a new unit of work.");
    private enum EntryState { Added, Attached, Removed }

    private abstract class Entry(object entity, Type mappedType, EntryState state)
    {
        public object Entity => entity;
        public Type MappedType => mappedType;
        public EntryState State { get; set; } = state;
        public abstract EntityKey Key { get; }
        public abstract bool KeyChanged { get; }
        public abstract bool HasChanges { get; }
        public abstract Action BeforeWrite();
        public abstract ValueTask<Result> WriteAsync(Database db, CancellationToken ct);
        public abstract void Accept();
    }

    private sealed class TypedEntry<T>(T row, IEntityAccessor<T> accessor, EntryState state) : Entry(row, typeof(T), state)
        where T : class
    {
        private EntitySnapshot<T> _snapshot = accessor.Snapshot(row);
        public override EntityKey Key => accessor.GetKey(row);
        public override bool KeyChanged => accessor.Map.Key.Columns.Any(c => _snapshot.IsChanged(row, c.Ordinal));
        public override bool HasChanges => State != EntryState.Attached || accessor.Map.Columns.Any(c => _snapshot.IsChanged(row, c.Ordinal));

        public override Action BeforeWrite()
        {
            const ColumnRoles written = ColumnRoles.Identity | ColumnRoles.ConcurrencyToken | ColumnRoles.CreatedAt |
                ColumnRoles.UpdatedAt | ColumnRoles.CreatedBy | ColumnRoles.UpdatedBy | ColumnRoles.TenantKey | ColumnRoles.SoftDelete;
            var previous = accessor.Map.Columns.Where(c => (c.Roles & written) != 0)
                .Select(c => (c.Ordinal, Value: accessor.GetValue(row, c.Ordinal))).ToArray();
            return () =>
            {
                foreach (var (ordinal, value) in previous)
                    if (!Equals(value, accessor.GetValue(row, ordinal))) accessor.SetValue(row, ordinal, value);
            };
        }

        public override async ValueTask<Result> WriteAsync(Database db, CancellationToken ct)
        {
            var repo = db.Repository<T>();
            if (State == EntryState.Removed)
            {
                var deleted = await repo.DeleteAsync(row, ct).ConfigureAwait(false);
                if (deleted.IsFailure) return deleted.Error!;
                if (!deleted.Value) return CL.Data.Errors.DataErrors.Concurrency(typeof(T).Name);
                return Result.Success();
            }
            var result = State == EntryState.Added ? await repo.InsertAsync(row, ct).ConfigureAwait(false)
                : await repo.UpdateAsync(row, _snapshot, ct).ConfigureAwait(false);
            return result.ToResult();
        }

        public override void Accept()
        {
            _snapshot = accessor.Snapshot(row);
            State = EntryState.Attached;
        }
    }
}
