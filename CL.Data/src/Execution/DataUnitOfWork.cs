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

    /// <summary>Captures the tenant for the lifetime of this tracking scope.</summary>
    internal DataUnitOfWork(Database db)
    {
        _tenant = db.CurrentTenant;
        _db = _tenant is null ? db : db.ForTenant(_tenant);
    }

    /// <summary>Starts tracking an existing row, returning the instance already tracked for that key when present.</summary>
    /// <param name="entity">Existing row whose current values become the original snapshot.</param>
    /// <returns>The tracked instance for this type and key. Use the returned object for subsequent edits.</returns>
    public Result<T> Attach<T>(T entity) where T : class => Track(entity, added: false);

    /// <summary>Schedules an insert. Use Relate to propagate a generated key to a dependent row.</summary>
    /// <param name="entity">New instance to insert at the next save.</param>
    /// <returns>The tracked instance. Generated values are populated during the write.</returns>
    public Result<T> Add<T>(T entity) where T : class => Track(entity, added: true);

    /// <summary>Schedules a new graph reachable through registered HasMany navigations. Every row must be new to the scope.</summary>
    /// <param name="root">New principal whose registered child collections should be traversed.</param>
    /// <returns>The staged root, or a validation error for an invalid graph.</returns>
    /// <remarks>Use Attach, Add and Relate separately for graphs mixing existing and new rows.</remarks>
    public Result<T> AddGraph<T>(T root) where T : class
    {
        ArgumentNullException.ThrowIfNull(root);
        if (_requiresReconciliation) return Reconcile();
        if (_db.Transaction?.Inactive is { } inactive) return inactive;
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

    /// <summary>Visits registered child collections once per object while staging a new graph.</summary>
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

    /// <summary>Registers a new or existing row and resolves duplicate attached keys to the tracked instance.</summary>
    private Result<T> Track<T>(T entity, bool added) where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (_requiresReconciliation) return Reconcile();
        if (_db.Transaction?.Inactive is { } inactive) return inactive;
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
    /// <param name="query">Builds a query on the scoped database and tenant view.</param>
    /// <param name="ct">Token used to cancel database work.</param>
    /// <returns>Tracked instances in query order. Repeated keys resolve to the original tracked object.</returns>
    public async ValueTask<Result<List<T>>> LoadAsync<T>(Func<QueryBuilder<T>, QueryBuilder<T>> query,
        CancellationToken ct = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(query);
        if (_requiresReconciliation) return Reconcile();
        if (_db.Transaction?.Inactive is { } inactive) return inactive;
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
    /// <param name="entity">Existing row to delete or newly added row to remove from the pending batch.</param>
    /// <returns>Success when the requested state change was recorded.</returns>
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
    /// <param name="parent">Tracked principal supplying the key.</param>
    /// <param name="child">Tracked dependent receiving that key.</param>
    /// <param name="relationship">Mapping that identifies the child foreign-key property.</param>
    /// <returns>Success when the dependency is recorded, or a validation error if it cannot be applied.</returns>
    public Result Relate<TParent, TChild, TKey>(TParent parent, TChild child, CollectionRelationship<TParent, TChild, TKey> relationship)
        where TParent : class where TChild : class where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(relationship);
        if (_requiresReconciliation) return Reconcile();
        if (_db.Transaction?.Inactive is { } inactive) return inactive;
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

    /// <summary>Records a dependent's foreign-key assignment, its principal and the action that can undo the assignment.</summary>
    private sealed record Link(Entry Principal, Entry Dependent, int Property, Func<bool> NeedsFixup, Func<Action> Fixup);

    /// <summary>Persists pending entries in dependency order inside one transaction. Snapshots advance after commit.</summary>
    /// <param name="ct">Token used to cancel database work.</param>
    /// <returns>The number of entries written, including zero when there is no pending work.</returns>
    /// <remarks>
    /// Snapshots advance only after commit. If the commit outcome is unknown, reconcile it before creating another scope.
    /// A scope created on a transaction view joins that transaction: the writes run under a savepoint, a failed save rolls
    /// back to it, and snapshots advance when the save succeeds. The caller still commits; if the caller's transaction rolls
    /// back afterwards, discard the scope.
    /// </remarks>
    public async ValueTask<Result<int>> SaveChangesAsync(CancellationToken ct = default)
    {
        if (_requiresReconciliation) return Reconcile();
        if (_db.Transaction?.Inactive is { } inactive) return inactive;
        var planned = PlanWrites();
        if (planned.IsFailure) return planned.Error!;
        var pending = planned.Value!;
        if (pending.Count == 0) return 0;
        foreach (var entry in pending)
            if (entry.State != EntryState.Added && entry.KeyChanged)   // a new row's key is free until it is inserted
                return DataErrors.Validation("The key of a tracked entity cannot be changed.");

        var joined = _db.Transaction;
        DataTransaction tx;
        Database target;
        string? savepoint = null;
        if (joined is null)
        {
            var started = await _db.BeginTransactionAsync(ct: ct).ConfigureAwait(false);
            if (started.IsFailure) return started.Error!;
            tx = started.Value!;
            target = tx.Db;
        }
        else
        {
            tx = joined;
            target = _db;
            savepoint = $"cl_uow_{Interlocked.Increment(ref s_savepoints)}";
            var marked = await tx.SavepointAsync(savepoint, ct).ConfigureAwait(false);
            if (marked.IsFailure) return marked.Error!;
        }

        var restore = new Stack<Action>();
        var saved = 0;
        async ValueTask<Error> RecoverAsync(Error original)
        {
            if (savepoint is null) return original;
            var name = savepoint;
            savepoint = null;
            if (tx.EndedByServer)
            {
                // A deadlock ended the transaction and its savepoints: report it as it is, so the caller can run the unit again.
                _requiresReconciliation = true;
                return original;
            }
            var recovered = await tx.RollbackToSavepointAsync(name, CancellationToken.None).ConfigureAwait(false);
            if (recovered.IsSuccess) return original;
            _requiresReconciliation = true;
            return DataErrors.RollbackFailed(original, recovered.Error!);
        }

        try
        {
            foreach (var entry in pending)
            {
                restore.Push(entry.BeforeWrite());
                if (entry.State != EntryState.Removed)
                    foreach (var link in _links.Where(l => l.Dependent == entry && l.NeedsFixup()))
                        restore.Push(link.Fixup());
                if (!entry.HasChanges) continue;   // linked to a new principal whose key it already had
                saved++;
                var written = await entry.WriteAsync(target, ct).ConfigureAwait(false);
                if (written.IsFailure) return await RecoverAsync(written.Error!).ConfigureAwait(false);
            }
            if (savepoint is null)
            {
                _requiresReconciliation = true;
                var committed = await tx.CommitAsync(ct).ConfigureAwait(false);
                if (committed.IsFailure)
                {
                    // Only an unknown outcome needs reconciling. After a definite rejection nothing was stored: the entries go
                    // back to pending and the scope can save again.
                    _requiresReconciliation = committed.Error!.Code == DataErrors.CommitUnconfirmedCode;
                    return committed.Error;
                }
            }
            else
            {
                var released = await tx.ReleaseSavepointAsync(savepoint, ct).ConfigureAwait(false);
                if (released.IsFailure) return await RecoverAsync(released.Error!).ConfigureAwait(false);
            }
            savepoint = null;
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
            return saved;
        }
        finally
        {
            // An unexpected exception still needs recovery. Preserve the exception and poison the scope on failure.
            if (savepoint is not null)
            {
                var recovered = await tx.RollbackToSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
                _requiresReconciliation = recovered.IsFailure;
            }
            if (!_requiresReconciliation)
                while (restore.TryPop(out var undo)) undo();
            if (joined is null) await tx.DisposeAsync().ConfigureAwait(false);   // rolls back unless committed
        }
    }

    private static long s_savepoints;

    /// <summary>Orders pending writes by foreign-key dependency and reports cycles or dangling tracked dependents.</summary>
    private Result<List<Entry>> PlanWrites()
    {
        var pending = _order.Where(e => e.HasChanges || _links.Any(l => l.Dependent == e &&
            // A new principal may get its key from the server, so a difference cannot be seen before it is inserted.
            (l.NeedsFixup() || (e.State != EntryState.Removed && l.Principal.State == EntryState.Added)))).ToList();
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

    /// <summary>Removes the entry, its relationships and any identity-map slot owned by the instance.</summary>
    private void Forget(Entry entry)
    {
        _order.Remove(entry);
        _links.RemoveAll(l => l.Principal == entry || l.Dependent == entry);
        _entries.Remove(entry.Entity);
        if (_identities.TryGetValue((entry.MappedType, entry.Key), out var owner) && ReferenceEquals(owner, entry.Entity))
            _identities.Remove((entry.MappedType, entry.Key));
    }

    /// <summary>Returns the failure used when the caller must determine whether the last commit succeeded.</summary>
    private static Error Reconcile() => DataErrors.Validation("Reconcile the transaction outcome and start a new unit of work.");
    /// <summary>Distinguishes pending inserts, tracked existing rows and scheduled deletes.</summary>
    private enum EntryState { Added, Attached, Removed }

    /// <summary>Exposes the operations needed to save a heterogeneous collection of tracked rows.</summary>
    private abstract class Entry(object entity, Type mappedType, EntryState state)
    {
        /// <summary>The instance whose pending changes belong to this entry.</summary>
        public object Entity => entity;
        /// <summary>The CLR type used to resolve the repository and identity key.</summary>
        public Type MappedType => mappedType;
        /// <summary>The write scheduled for this entry.</summary>
        public EntryState State { get; set; } = state;
        /// <summary>The current mapped primary key, including every composite-key component.</summary>
        public abstract EntityKey Key { get; }
        /// <summary>Whether the tracked primary key differs from the accepted snapshot.</summary>
        public abstract bool KeyChanged { get; }
        /// <summary>Whether a scheduled operation or a changed mapped value requires a write.</summary>
        public abstract bool HasChanges { get; }
        /// <summary>Captures values that a repository write can modify and returns their restoration action.</summary>
        public abstract Action BeforeWrite();
        /// <summary>Runs the scheduled repository operation on the transaction's database view.</summary>
        public abstract ValueTask<Result> WriteAsync(Database db, CancellationToken ct);
        /// <summary>Accepts the saved values as the next change-tracking baseline.</summary>
        public abstract void Accept();
    }

    /// <summary>Uses the mapped accessor to compare snapshots, write a row and restore generated values after a failed batch.</summary>
    private sealed class TypedEntry<T>(T row, IEntityAccessor<T> accessor, EntryState state) : Entry(row, typeof(T), state)
        where T : class
    {
        private EntitySnapshot<T> _snapshot = accessor.Snapshot(row);
        /// <inheritdoc />
        public override EntityKey Key => accessor.GetKey(row);
        /// <inheritdoc />
        public override bool KeyChanged => accessor.Map.Key.Columns.Any(c => _snapshot.IsChanged(row, c.Ordinal));
        /// <inheritdoc />
        public override bool HasChanges => State != EntryState.Attached || accessor.Map.Columns.Any(c => _snapshot.IsChanged(row, c.Ordinal));

        /// <inheritdoc />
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

        /// <inheritdoc />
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

        /// <inheritdoc />
        public override void Accept()
        {
            _snapshot = accessor.Snapshot(row);
            State = EntryState.Attached;
        }
    }
}
