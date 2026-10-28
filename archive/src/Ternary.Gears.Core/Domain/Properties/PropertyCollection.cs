using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;


namespace Ternary.Gears;

public class PropertyCollection : IPropertyCollection
{
    private readonly ConcurrentDictionary<string, object> _collection;
    private FrozenDictionary<string, object> _frozen => _collection.ToFrozenDictionary();
    internal PropertyCollection(int concurrency, int capacity = 1000 * 1000, IEqualityComparer<string>? comparer = null)
    {
        _collection = new ConcurrentDictionary<string, object>(concurrency, capacity, comparer ?? StringComparer.OrdinalIgnoreCase);

    }
    internal PropertyCollection WithProperties(Dictionary<string,object> properties)
    {
        foreach(var pair in properties)
        {
            Set(pair.Key, pair.Value);
        }
        return this;
    }
    public int Count => _frozen.Count;
    public ImmutableArray<string> Keys => _frozen.Keys;
    public ImmutableArray<object> Values => _frozen.Values;
    public void Clear() => _collection.Clear();
    public object? Remove(string key) => _collection.TryRemove(key, out object? removedValue) ? removedValue : null;
    public T? Remove<T>(string key) => (T?)Remove(key);
    /// <summary>
    /// Attempts to set the value in the global properties.
    /// </summary>
    /// <param name="key"></param>
    /// <param name="value"></param>
    /// <param name="updateIfExists">The default is true, if set false an exception is thrown if the value already exists.</param>
    /// <exception cref="Exception"></exception>
    public void Set(string key, object value, bool updateIfExists = true)
    {
        _collection.TryGetValue(key, out object? e);
        if (e != null && updateIfExists)
        {
            if (!_collection.TryRemove(KeyValuePair.Create<string, object>(key, value))
                || !_collection.TryAdd(key, value))
                throw new Exception($"Failed to add key {key} to the collection because it already exists and could not be removed.");
        }
        else if (e != null && !updateIfExists)
            throw new Exception($"Failed to add key {key} to the collection because it already exists and option `updateIfExsting` was set to false.");
        else if (!_collection.TryAdd(key, value))
            throw new Exception($"Failed to add key {key} to the collection because it already exists and option `updateIfExsting` was set to false.");
    }
    /// <summary>
    /// Returns the property value as an object.
    /// </summary>
    /// <param name="key"></param>
    /// <returns></returns>
    public object Get(string key)
    {
        _collection.TryGetValue(key, out object? e);
        return e;
    }
    /// <summary>
    /// Return the property value as the intended type. There is no validation to check for invalid casting.
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="key"></param>
    /// <returns></returns>
    public T Get<T>(string key) where T : class => (T)Get(key);
}
