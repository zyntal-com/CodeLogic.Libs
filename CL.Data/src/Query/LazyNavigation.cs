using System.Collections;
using CL.Data.Errors;
using CL.Data.Execution;
using CodeLogic.Core.Results;

namespace CL.Data.Query;

/// <summary>How a unit of work's lazy navigations behave when they are read before they are loaded.</summary>
public enum LazyLoadMode
{
    /// <summary>Reading an unloaded navigation throws <see cref="InvalidOperationException"/>: await <c>LoadAsync</c> first
    /// (the default; nothing blocks a thread on database I/O).</summary>
    Async,

    /// <summary>Reading an unloaded navigation loads it, blocking the calling thread until the database answers. Convenient
    /// in scripts and tests; avoid it where threads are scarce.</summary>
    Blocking,
}

/// <summary>
/// A navigation property that a unit of work can load when it is first needed (<see cref="LazyList{T}"/>,
/// <see cref="LazyRef{T}"/>). Declare it with <c>NavigationMapping.HasMany</c> or <c>NavigationMapping.HasOne</c>; mappers
/// never treat it as a column. Outside a unit of work it is a plain holder: it contains what was assigned or included.
/// </summary>
public abstract class LazyNavigation
{
    private Func<CancellationToken, ValueTask<Result>>? _loader;
    private DataUnitOfWork? _owner;

    /// <summary>Whether the contents are known: loaded, included, assigned, or never bound to a unit of work.</summary>
    public bool IsLoaded { get; private protected set; } = true;

    /// <summary>Loads the navigation if it is not loaded yet. A unit of work loads it for every tracked entity of the same type
    /// that has it unloaded, in one query per batch of keys, so a loop over many entities does not run one query each.</summary>
    public async ValueTask<Result> LoadAsync(CancellationToken ct = default)
    {
        if (IsLoaded) return Result.Success();
        if (_loader is null) return DataErrors.Validation("The navigation is not bound to a unit of work.");
        return await _loader(ct).ConfigureAwait(false);
    }

    /// <summary>Binds the loader of a unit of work. An empty navigation becomes unloaded; one with contents keeps them.</summary>
    internal void Bind(DataUnitOfWork owner, Func<CancellationToken, ValueTask<Result>> loader)
    {
        _owner = owner;
        _loader = loader;
        if (IsEmpty) IsLoaded = false;
    }

    /// <summary>True when <paramref name="owner"/> bound this navigation.</summary>
    internal bool IsBoundTo(DataUnitOfWork owner) => ReferenceEquals(_owner, owner);

    /// <summary>True when nothing was put in the navigation.</summary>
    private protected abstract bool IsEmpty { get; }

    /// <summary>Loads first when allowed, or explains why the navigation cannot be read yet.</summary>
    private protected void EnsureLoaded()
    {
        if (IsLoaded) return;
        if (_owner?.LazyLoading != LazyLoadMode.Blocking)
            throw new InvalidOperationException(
                $"The {GetType().Name.Split('`')[0]} is not loaded yet: await LoadAsync() first, include it, or set the unit of work's LazyLoading to Blocking.");
        var loaded = LoadAsync().AsTask().GetAwaiter().GetResult();
        if (loaded.IsFailure) throw new DataQueryException(loaded.Error!);
    }
}

/// <summary>
/// A collection navigation that loads on first use inside a unit of work. Reading or changing it before it is loaded either
/// loads it (<see cref="LazyLoadMode.Blocking"/>) or throws (<see cref="LazyLoadMode.Async"/>, the default): await
/// <see cref="LazyNavigation.LoadAsync"/> first. Once loaded, a save inserts added children and deletes removed ones as for
/// any tracked collection.
/// </summary>
/// <typeparam name="T">The child entity.</typeparam>
public sealed class LazyList<T> : LazyNavigation, IList<T>, IReadOnlyList<T>
{
    private List<T> _items;

    /// <summary>An empty list (a new entity's children, or a navigation a unit of work will load).</summary>
    public LazyList() => _items = [];

    /// <summary>A list holding <paramref name="items"/>.</summary>
    public LazyList(IEnumerable<T> items) => _items = [.. items];

    /// <summary>Replaces the contents with loaded rows.</summary>
    internal void SetLoaded(IEnumerable<T> items)
    {
        _items = [.. items];
        IsLoaded = true;
    }

    /// <inheritdoc />
    private protected override bool IsEmpty => _items.Count == 0;

    /// <inheritdoc />
    public T this[int index]
    {
        get { EnsureLoaded(); return _items[index]; }
        set { EnsureLoaded(); _items[index] = value; }
    }

    /// <inheritdoc />
    public int Count { get { EnsureLoaded(); return _items.Count; } }

    /// <inheritdoc />
    public bool IsReadOnly => false;

    /// <inheritdoc />
    public void Add(T item) { EnsureLoaded(); _items.Add(item); }

    /// <inheritdoc />
    public void Clear() { EnsureLoaded(); _items.Clear(); }

    /// <inheritdoc />
    public bool Contains(T item) { EnsureLoaded(); return _items.Contains(item); }

    /// <inheritdoc />
    public void CopyTo(T[] array, int arrayIndex) { EnsureLoaded(); _items.CopyTo(array, arrayIndex); }

    /// <inheritdoc />
    public int IndexOf(T item) { EnsureLoaded(); return _items.IndexOf(item); }

    /// <inheritdoc />
    public void Insert(int index, T item) { EnsureLoaded(); _items.Insert(index, item); }

    /// <inheritdoc />
    public bool Remove(T item) { EnsureLoaded(); return _items.Remove(item); }

    /// <inheritdoc />
    public void RemoveAt(int index) { EnsureLoaded(); _items.RemoveAt(index); }

    /// <summary>Removes every child that matches <paramref name="match"/>; returns how many were removed.</summary>
    public int RemoveAll(Predicate<T> match) { EnsureLoaded(); return _items.RemoveAll(match); }

    /// <inheritdoc />
    public IEnumerator<T> GetEnumerator() { EnsureLoaded(); return _items.GetEnumerator(); }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// A reference navigation (the row a foreign key points at) that loads on first use inside a unit of work; see
/// <see cref="LazyList{T}"/> for the loading rules. Assigning <see cref="Value"/> does not change the foreign key: set the
/// key property to point the row elsewhere.
/// </summary>
/// <typeparam name="T">The related entity.</typeparam>
public sealed class LazyRef<T> : LazyNavigation where T : class
{
    private T? _value;

    /// <summary>A reference with no value yet (loaded later by a unit of work).</summary>
    public LazyRef() { }

    /// <summary>A reference holding <paramref name="value"/>.</summary>
    public LazyRef(T? value) => _value = value;

    /// <summary>The related row, or null when the key matches nothing.</summary>
    public T? Value
    {
        get { EnsureLoaded(); return _value; }
        set { _value = value; IsLoaded = true; }
    }

    /// <summary>Loads the reference if needed and returns it.</summary>
    public async ValueTask<Result<T?>> GetAsync(CancellationToken ct = default)
    {
        var loaded = await LoadAsync(ct).ConfigureAwait(false);
        return loaded.IsSuccess ? Result<T?>.Success(_value) : loaded.Error!;
    }

    /// <summary>Sets the loaded row.</summary>
    internal void SetLoaded(T? value)
    {
        _value = value;
        IsLoaded = true;
    }

    /// <inheritdoc />
    private protected override bool IsEmpty => _value is null;
}
