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
    private readonly Dictionary<(Entry Dependent, int Property), Link> _links = [];   // a foreign key has one principal
    private readonly Dictionary<(object Parent, object Relationship), TrackedCollection> _collections = [];
    // What the last detection of collection changes staged; undone before the next one.
    private readonly HashSet<Entry> _detected = [];
    private readonly HashSet<Entry> _orphaned = [];
    private readonly List<(Link Added, Link? Replaced)> _detectedLinks = [];
    private readonly HashSet<(Entry Child, Entry Parent)> _movedFromRemoved = [];
    private bool _detecting;
    private bool _requiresReconciliation;

    /// <summary>Captures the tenant for the lifetime of this tracking scope.</summary>
    internal DataUnitOfWork(Database db)
    {
        _tenant = db.CurrentTenant;
        _db = _tenant is null ? db : db.ForTenant(_tenant);
    }

    /// <summary>
    /// A query whose entities this scope tracks: each row comes back as the instance already tracked for its key, or is
    /// attached as it is read, so edits to it are saved by <see cref="SaveChangesAsync"/> without calling
    /// <see cref="Attach{T}"/>. A tracked instance keeps its in-memory values when a later query reads the row again.
    /// Includes and joins on this query are tracked too; <see cref="QueryBuilder{T}.AsNoTracking"/> opts out.
    /// </summary>
    public QueryBuilder<T> Query<T>() where T : class => _db.Query<T>().TrackedBy(this);

    /// <summary>How lazy navigations (<see cref="LazyList{T}"/>, <see cref="LazyRef{T}"/>) of entities tracked here behave when
    /// read before they are loaded. The default, <see cref="LazyLoadMode.Async"/>, throws until <c>LoadAsync</c> has run.</summary>
    public LazyLoadMode LazyLoading { get; set; } = LazyLoadMode.Async;

    /// <summary>Whether the next save has work to do: a pending insert or delete, a changed column, or a changed
    /// tracked collection.</summary>
    public bool HasChanges
    {
        get
        {
            // Writes staged by an earlier collection detection are worked out again at save: the collections decide.
            if (_order.Any(e => e.HasChanges && !_detected.Contains(e) && !_orphaned.Contains(e))) return true;
            foreach (var collection in _collections.Values)
                if (collection.Changed(this)) return true;
            return false;
        }
    }

    /// <summary>Fails when the scope cannot read or write any more (an unknown commit outcome, an ended transaction).</summary>
    internal Result Ready()
    {
        if (_requiresReconciliation) return Reconcile();
        if (_db.Transaction?.Inactive is { } inactive) return inactive;
        return Result.Success();
    }

    /// <summary>The tracked instance for <paramref name="row"/>'s key, attaching <paramref name="row"/> when there is none.
    /// Keyless mappings and value types are returned as they are.</summary>
    internal T Resolve<T>(T row, IEntityAccessor<T> accessor)
    {
        if (row is null || typeof(T).IsValueType || accessor.Map.Key.IsEmpty) return row;
        if (_entries.ContainsKey(row)) return row;
        var key = accessor.GetKey(row);
        if (_identities.TryGetValue((typeof(T), key), out var existing)) return (T)existing;
        var entry = new TypedEntry<T>(row, accessor, EntryState.Attached);
        _entries.Add(row, entry);
        _order.Add(entry);
        _identities.Add((typeof(T), key), row);
        BindNavigations(row);
        return row;
    }

    /// <summary>Binds the lazy navigations declared for the entity's type and its base types.</summary>
    private void BindNavigations(object entity)
    {
        if (NavigationMapping.LazyBinders.IsEmpty) return;
        for (var type = entity.GetType(); type is not null && type != typeof(object); type = type.BaseType)
            if (NavigationMapping.LazyBinders.TryGetValue(type, out var binders))
                foreach (var bind in binders) bind(this, entity);
    }

    /// <summary>Gives a lazy navigation a loader that loads it, with the same navigation of every other tracked entity
    /// of the type that still has it unloaded.</summary>
    internal void BindLazy<TParent, TRelated>(LazyNavigation navigation, TParent parent, EntityRelationship<TParent, TRelated> relationship,
        Func<TParent, LazyNavigation?> get) where TParent : class =>
        navigation.Bind(this, ct => LoadLazyAsync(parent, relationship, get, ct));

    private async ValueTask<Result> LoadLazyAsync<TParent, TRelated>(TParent parent, EntityRelationship<TParent, TRelated> relationship,
        Func<TParent, LazyNavigation?> get, CancellationToken ct) where TParent : class
    {
        var ready = Ready();
        if (ready.IsFailure) return ready;
        List<TParent> parents = [parent];
        foreach (var entry in _order)
            if (entry.State == EntryState.Attached && entry.Entity is TParent other && !ReferenceEquals(other, parent) &&
                get(other) is { IsLoaded: false } navigation && navigation.IsBoundTo(this))
                parents.Add(other);
        var loaded = await relationship.LoadAsync(_db, parents, new GraphIdentityMap(this), ct).ConfigureAwait(false);
        return loaded.IsSuccess ? Result.Success() : loaded.Error!;
    }

    /// <summary>Resolves one row read by a tracked query.</summary>
    internal T ResolveOne<T>(T row)
    {
        if (row is null || typeof(T).IsValueType) return row;
        var accessor = EntityAccessorRegistry.Get<T>();
        return accessor.IsSuccess ? Resolve(row, accessor.Value!) : row;
    }

    /// <summary>Resolves every row of a tracked query in place.</summary>
    internal Result<List<T>> ResolveAll<T>(List<T> rows)
    {
        if (rows.Count == 0 || typeof(T).IsValueType) return rows;
        var accessor = EntityAccessorRegistry.Get<T>();
        if (accessor.IsFailure) return rows;
        for (var i = 0; i < rows.Count; i++) rows[i] = Resolve(rows[i], accessor.Value!);
        return rows;
    }

    /// <summary>True when the parent's tracked collection has changes that were not saved: reading it again must not replace it.</summary>
    internal bool HasUnsavedCollection(object parent, object relationship) =>
        _collections.TryGetValue((parent, relationship), out var collection) && collection.Changed(this);

    /// <summary>Remembers the children an include assigned to a tracked parent, so a save can find added and removed ones.</summary>
    internal void TrackCollection<TParent, TChild, TKey>(TParent parent, CollectionRelationship<TParent, TChild, TKey> relationship,
        IEnumerable<TChild> loaded) where TParent : class where TChild : class where TKey : notnull
    {
        if (relationship.Navigation is null || !_entries.ContainsKey(parent)) return;
        _collections[(parent, relationship.Identity)] = new TrackedCollection<TParent, TChild, TKey>(parent, relationship, loaded);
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
        foreach (var (key, link) in staged._links) _links[key] = link;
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
        if (remember)
        {
            _identities.Add((typeof(T), key), entity);
            BindNavigations(entity);
        }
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
        if (entry.State == EntryState.Added) Forget([entry]);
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
        var link = new Link(principal, dependent, fk.Ordinal,
            () => !Equals(accessor.GetValue(child, fk.Ordinal), relationship.Key(parent)),
            () =>
            {
                var previous = accessor.GetValue(child, fk.Ordinal);
                accessor.SetValue(child, fk.Ordinal, relationship.Key(parent));
                return () => accessor.SetValue(child, fk.Ordinal, previous);
            });
        if (_detecting) _detectedLinks.Add((link, _links.GetValueOrDefault((dependent, fk.Ordinal))));
        _links[(dependent, fk.Ordinal)] = link;
        return Result.Success();
    }

    /// <summary>Records a dependent's foreign-key assignment, its principal and the action that can undo the assignment.</summary>
    private sealed class Link(Entry principal, Entry dependent, int property, Func<bool> needsFixup, Func<Action> fixup)
    {
        public Entry Principal => principal;
        public Entry Dependent => dependent;
        public int Property => property;
        /// <summary>Whether the dependent does not hold the principal's key (yet).</summary>
        public bool NeedsFixup => needsFixup();
        public Action Fixup() => fixup();
        /// <summary>Set once a save stored the key. A foreign key that differs after that was changed by the caller, and wins.</summary>
        public bool Saved { get; set; }
    }

    /// <summary>The writes of a save in order, and the links of each dependent.</summary>
    private sealed record WritePlan(List<Entry> Writes, ILookup<Entry, Link> Links);

    /// <summary>Most new rows sent in one call; below the size at which inserts switch to the native bulk path.</summary>
    private int InsertBatch => _db.Config.BulkThreshold > 0 ? Math.Clamp(_db.Config.BulkThreshold - 1, 1, 500) : 500;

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
        var detected = DetectCollectionChanges();
        if (detected.IsFailure) return detected.Error!;
        var planned = PlanWrites();
        if (planned.IsFailure) return planned.Error!;
        var pending = planned.Value!.Writes;
        var links = planned.Value.Links;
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
            HashSet<Entry> batch = [];
            for (var next = 0; next < pending.Count;)
            {
                // New rows of one type that follow each other go out together, unless one needs the key of another.
                var first = pending[next];
                List<Entry> group = [];
                batch.Clear();
                do
                {
                    var entry = pending[next];
                    if (group.Count > 0 && links[entry].Any(l => batch.Contains(l.Principal))) break;
                    restore.Push(entry.BeforeWrite());
                    if (entry.State != EntryState.Removed)
                        foreach (var link in links[entry])
                            if (link.NeedsFixup) restore.Push(link.Fixup());
                    next++;
                    if (!entry.HasChanges) continue;   // linked to a new principal whose key it already had
                    group.Add(entry);
                    batch.Add(entry);
                }
                while (next < pending.Count && first.State == EntryState.Added && group.Count < InsertBatch
                    && pending[next].State == EntryState.Added && pending[next].MappedType == first.MappedType);

                if (group.Count == 0) continue;
                saved += group.Count;
                var written = group.Count == 1 ? await first.WriteAsync(target, ct).ConfigureAwait(false)
                    : await first.InsertAsync(target, group, ct).ConfigureAwait(false);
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
            Forget(pending.Where(e => e.State == EntryState.Removed).ToHashSet());
            foreach (var entry in pending)
            {
                if (entry.State == EntryState.Removed) continue;
                entry.Accept();
                _identities[(entry.MappedType, entry.Key)] = entry.Entity;
            }
            foreach (var link in _links.Values) link.Saved = true;
            AcceptCollections();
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

    /// <summary>
    /// Orders pending writes by foreign-key dependency, otherwise as they were tracked, and reports cycles or dangling
    /// tracked dependents.
    /// </summary>
    private Result<WritePlan> PlanWrites()
    {
        foreach (var (key, link) in _links.ToArray())
            if (link.Saved && link.NeedsFixup) _links.Remove(key);   // the caller pointed the row elsewhere since
        var links = _links.Values.ToLookup(l => l.Dependent);
        var pending = _order.Where(e => e.HasChanges || links[e].Any(l =>
            // A new principal may get its key from the server, so a difference cannot be seen before it is inserted.
            l.NeedsFixup || (e.State != EntryState.Removed && l.Principal.State == EntryState.Added))).ToList();
        if (_links.Count == 0 && _movedFromRemoved.Count == 0) return new WritePlan(pending, links);
        if (_links.Values.Any(l => l.Principal.State == EntryState.Removed && l.Dependent.State != EntryState.Removed))
            return DataErrors.Validation("A tracked dependent still references a removed principal.");

        // What each write waits for: a row for its new principal, a removed principal for its removed dependents and for the
        // children that moved to another parent.
        var position = new Dictionary<Entry, int>(pending.Count);
        for (var i = 0; i < pending.Count; i++) position.Add(pending[i], i);
        var waitsFor = new int[pending.Count];
        var releases = new List<int>?[pending.Count];
        void Order(Entry before, Entry after)
        {
            if (!position.TryGetValue(before, out var b) || !position.TryGetValue(after, out var a)) return;
            waitsFor[a]++;
            (releases[b] ??= []).Add(a);
        }
        foreach (var link in _links.Values)
        {
            if (link.Dependent.State != EntryState.Removed) Order(link.Principal, link.Dependent);
            else if (link.Principal.State == EntryState.Removed) Order(link.Dependent, link.Principal);
        }
        foreach (var (child, parent) in _movedFromRemoved) Order(child, parent);

        var ordered = new List<Entry>(pending.Count);
        var ready = new PriorityQueue<int, int>();
        for (var i = 0; i < pending.Count; i++)
            if (waitsFor[i] == 0) ready.Enqueue(i, i);
        while (ready.TryDequeue(out var i, out _))
        {
            ordered.Add(pending[i]);
            foreach (var next in releases[i] ?? [])
                if (--waitsFor[next] == 0) ready.Enqueue(next, next);
        }
        return ordered.Count == pending.Count ? new WritePlan(ordered, links)
            : DataErrors.Validation("The tracked writes contain a dependency cycle.");
    }

    /// <summary>
    /// Turns edits to tracked collections into tracked writes: a new child is inserted (with the rows reachable from it
    /// through registered navigations) and linked to its parent, a child moved from another tracked collection gets the
    /// new parent's key, and a child that left every tracked collection is deleted when its relationship's
    /// <see cref="OrphanAction"/> says so. Children of a removed parent are deleted with it under the same rule. A child
    /// whose foreign key the caller pointed at another parent has moved and is not deleted.
    /// What an earlier detection staged and was not saved is undone first, so detection can run before every save.
    /// </summary>
    private Result DetectCollectionChanges()
    {
        if (_collections.Count == 0) return Result.Success();
        for (var i = _detectedLinks.Count - 1; i >= 0; i--)
        {
            var (added, replaced) = _detectedLinks[i];
            var key = (added.Dependent, added.Property);
            if (_links.GetValueOrDefault(key) != added) continue;   // the caller linked the row since
            if (replaced is null || !_entries.ContainsKey(replaced.Principal.Entity)) _links.Remove(key);
            else _links[key] = replaced;
        }
        Forget(_detected.Where(e => e.State == EntryState.Added && _entries.ContainsKey(e.Entity)).ToHashSet());
        foreach (var entry in _orphaned)
            if (entry.State == EntryState.Removed && _entries.ContainsKey(entry.Entity)) entry.State = EntryState.Attached;
        ClearDetected();

        // A child still held by any tracked collection is not an orphan, even when it left the one it was loaded in.
        var held = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var collection in _collections.Values)
        {
            var current = collection.Current();
            if (current.IsFailure) return current.Error!;
            if (!collection.ParentRemoved(this)) held.UnionWith(current.Value!);
        }
        var known = _order.ToHashSet();
        _detecting = true;
        try
        {
            foreach (var collection in _collections.Values)
            {
                var applied = collection.Apply(this, held);
                if (applied.IsFailure) return applied;
            }
            return Result.Success();
        }
        finally
        {
            _detecting = false;
            _detected.UnionWith(_order.Where(e => e.State == EntryState.Added && !known.Contains(e)));
        }
    }

    private void ClearDetected()
    {
        _detected.Clear();
        _orphaned.Clear();
        _detectedLinks.Clear();
        _movedFromRemoved.Clear();
    }

    /// <summary>Marks a child that left its tracked collections for deletion, remembering it so detection can undo that.</summary>
    private void Orphan(object child)
    {
        if (!_entries.TryGetValue(child, out var entry) || entry.State == EntryState.Removed) return;
        if (entry.State == EntryState.Added) { Forget([entry]); return; }
        entry.State = EntryState.Removed;
        _orphaned.Add(entry);
    }

    /// <summary>After a save, the saved collection contents become the baseline; collections of deleted parents are dropped.</summary>
    private void AcceptCollections()
    {
        foreach (var (key, collection) in _collections.ToArray())
        {
            if (!_entries.ContainsKey(key.Parent)) _collections.Remove(key);
            else collection.Accept();
        }
        ClearDetected();
    }

    /// <summary>The children an include assigned to one tracked parent, compared with the navigation at save time.</summary>
    private abstract class TrackedCollection
    {
        /// <summary>The navigation's current children (an error for a null child).</summary>
        public abstract Result<List<object>> Current();
        /// <summary>True when the parent is scheduled for deletion.</summary>
        public abstract bool ParentRemoved(DataUnitOfWork work);
        /// <summary>Whether the navigation differs from the baseline.</summary>
        public abstract bool Changed(DataUnitOfWork work);
        /// <summary>Stages inserts, links and orphan deletes for the differences.</summary>
        public abstract Result Apply(DataUnitOfWork work, HashSet<object> held);
        /// <summary>Makes the current children the baseline.</summary>
        public abstract void Accept();
    }

    private sealed class TrackedCollection<TParent, TChild, TKey>(TParent parent, CollectionRelationship<TParent, TChild, TKey> relationship,
        IEnumerable<TChild> loaded) : TrackedCollection where TParent : class where TChild : class where TKey : notnull
    {
        private HashSet<object> _baseline = new(loaded, ReferenceEqualityComparer.Instance);

        public override Result<List<object>> Current()
        {
            List<object> children = [];
            foreach (var child in relationship.Navigation!(parent) ?? [])
            {
                if (child is null) return DataErrors.Validation($"A tracked {typeof(TParent).Name} collection contains a null {typeof(TChild).Name}.");
                children.Add(child);
            }
            return children;
        }

        public override bool ParentRemoved(DataUnitOfWork work) =>
            work._entries.TryGetValue(parent, out var entry) && entry.State == EntryState.Removed;

        public override bool Changed(DataUnitOfWork work)
        {
            var current = Current();
            if (current.IsFailure) return true;
            if (ParentRemoved(work)) return current.Value!.Count > 0;
            return current.Value!.Count != _baseline.Count || current.Value.Any(child => !_baseline.Contains(child));
        }

        public override Result Apply(DataUnitOfWork work, HashSet<object> held)
        {
            if (!work._entries.ContainsKey(parent)) return Result.Success();   // the parent left the scope
            var current = Current();
            if (current.IsFailure) return current.Error!;
            if (ParentRemoved(work))
            {
                if (relationship.Orphans != OrphanAction.Delete) return Result.Success();
                // The children it holds, and those taken out of it since they were loaded.
                foreach (TChild child in current.Value!.Union(_baseline, ReferenceEqualityComparer.Instance))
                {
                    if (!work._entries.TryGetValue(child, out var entry)) continue;   // never saved: nothing to delete
                    if (held.Contains(child) || Moved(child))
                    {
                        // Its new foreign key is stored before the old parent goes.
                        work._movedFromRemoved.Add((entry, work._entries[parent]));
                        continue;
                    }
                    var linked = work.Relate(parent, child, relationship);   // children are deleted before their parent
                    if (linked.IsFailure) return linked;
                    work.Orphan(child);
                }
                return Result.Success();
            }
            foreach (TChild child in current.Value!)
            {
                if (!work._entries.ContainsKey(child))
                {
                    var added = work.VisitNewGraph(child);
                    if (added.IsFailure) return added;
                }
                if (_baseline.Contains(child)) continue;
                var related = work.Relate(parent, child, relationship);
                if (related.IsFailure) return related;
            }
            if (relationship.Orphans == OrphanAction.Delete)
                foreach (var child in _baseline)
                    if (!held.Contains(child) && !Moved((TChild)child)) work.Orphan(child);
            return Result.Success();
        }

        /// <summary>True when the child's foreign key no longer names this parent.</summary>
        private bool Moved(TChild child) => EntityAccessorRegistry.Get<TChild>() is { IsSuccess: true } accessor
            && accessor.Value!.Map.FindProperty(relationship.ForeignKey) is { } foreignKey
            && !Equals(accessor.Value.GetValue(child, foreignKey.Ordinal), relationship.Key(parent));

        public override void Accept()
        {
            var current = Current();
            if (current.IsSuccess) _baseline = new(current.Value!, ReferenceEqualityComparer.Instance);
        }
    }

    /// <summary>Removes the entries, their relationships and any identity-map slots owned by the instances.</summary>
    private void Forget(HashSet<Entry> entries)
    {
        if (entries.Count == 0) return;
        _order.RemoveAll(entries.Contains);
        foreach (var (key, link) in _links.ToArray())
            if (entries.Contains(link.Principal) || entries.Contains(link.Dependent)) _links.Remove(key);
        foreach (var entry in entries)
        {
            _entries.Remove(entry.Entity);
            if (_identities.TryGetValue((entry.MappedType, entry.Key), out var owner) && ReferenceEquals(owner, entry.Entity))
                _identities.Remove((entry.MappedType, entry.Key));
        }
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
        /// <summary>Inserts new rows of this entry's mapped type (this one included) in as few statements as fit.</summary>
        public abstract ValueTask<Result> InsertAsync(Database db, IReadOnlyList<Entry> entries, CancellationToken ct);
        /// <summary>Accepts the saved values as the next change-tracking baseline.</summary>
        public abstract void Accept();
    }

    /// <summary>Uses the mapped accessor to compare snapshots, write a row and restore generated values after a failed batch.</summary>
    private sealed class TypedEntry<T>(T row, IEntityAccessor<T> accessor, EntryState state) : Entry(row!, typeof(T), state)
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
        public override async ValueTask<Result> InsertAsync(Database db, IReadOnlyList<Entry> entries, CancellationToken ct) =>
            (await db.Repository<T>().InsertManyAsync(entries.Select(e => (T)e.Entity).ToArray(), ct).ConfigureAwait(false)).ToResult();

        /// <inheritdoc />
        public override void Accept()
        {
            _snapshot = accessor.Snapshot(row);
            State = EntryState.Attached;
        }
    }
}
