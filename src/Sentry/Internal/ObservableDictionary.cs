namespace Sentry.Internal;

internal sealed class ObservableDictionary<TKey, TValue>(IDictionary<TKey, TValue> inner, Action onChanged)
    : IDictionary<TKey, TValue>, IReadOnlyDictionary<TKey, TValue>
    where TKey : notnull
{
    public TValue this[TKey key]
    {
        get => inner[key];
        set
        {
            if (inner.TryGetValue(key, out var current) && EqualityComparer<TValue>.Default.Equals(current, value))
            {
                return;
            }

            inner[key] = value;
            onChanged();
        }
    }

    public ICollection<TKey> Keys => inner.Keys;

    public ICollection<TValue> Values => inner.Values;

    IEnumerable<TKey> IReadOnlyDictionary<TKey, TValue>.Keys => Keys;

    IEnumerable<TValue> IReadOnlyDictionary<TKey, TValue>.Values => Values;

    public int Count => inner.Count;

    public bool IsReadOnly => inner.IsReadOnly;

    public void Add(TKey key, TValue value)
    {
        inner.Add(key, value);
        onChanged();
    }

    public void Add(KeyValuePair<TKey, TValue> item)
    {
        inner.Add(item);
        onChanged();
    }

    public void Clear()
    {
        inner.Clear();
        onChanged();
    }

    public bool Remove(TKey key) => NotifyIf(inner.Remove(key));

    public bool Remove(KeyValuePair<TKey, TValue> item) => NotifyIf(inner.Remove(item));

    public bool Contains(KeyValuePair<TKey, TValue> item) => inner.Contains(item);

    public bool ContainsKey(TKey key) => inner.ContainsKey(key);

    public bool TryGetValue(TKey key, out TValue value) => inner.TryGetValue(key, out value!);

    public void CopyTo(KeyValuePair<TKey, TValue>[] array, int arrayIndex) => inner.CopyTo(array, arrayIndex);

    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => inner.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private bool NotifyIf(bool changed)
    {
        if (changed)
        {
            onChanged();
        }

        return changed;
    }
}
