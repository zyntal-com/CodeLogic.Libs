using System.Collections;

namespace DeviceProtocols.Tests.Mocks;

/// <summary>
/// What a mock recorded. The driver's threads add to it while the test reads it: every member locks the list itself, and
/// enumerating goes over a copy. <c>lock (list)</c> around several reads keeps them consistent with each other.
/// </summary>
public sealed class RecordedList<T> : IReadOnlyList<T>
{
    private readonly List<T> _items = [];

    public int Count { get { lock (this) return _items.Count; } }

    public T this[int index] { get { lock (this) return _items[index]; } }

    public void Add(T item) { lock (this) _items.Add(item); }

    public void AddRange(IEnumerable<T> items) { lock (this) _items.AddRange(items); }

    public void Clear() { lock (this) _items.Clear(); }

    public IEnumerator<T> GetEnumerator()
    {
        T[] copy;
        lock (this) copy = [.. _items];
        return ((IEnumerable<T>)copy).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
