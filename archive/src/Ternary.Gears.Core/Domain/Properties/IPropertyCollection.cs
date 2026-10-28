using System.Collections.Immutable;

namespace Ternary.Gears;

public interface IPropertyCollection
{
    int Count { get; }
    ImmutableArray<string> Keys { get; }
    ImmutableArray<object> Values { get; }
    void Clear();
    object? Remove(string key);
    T? Remove<T>(string key);
    /// <summary>
    /// Attempts to set the value in the global properties.
    /// </summary>
    /// <param name="key"></param>
    /// <param name="value"></param>
    /// <param name="updateIfExists">The default is true, if set false an exception is thrown if the value already exists.</param>
    /// <exception cref="Exception"></exception>
    void Set(string key, object value, bool updateIfExists = true);
    /// <summary>
    /// Returns the property value as an object.
    /// </summary>
    /// <param name="key"></param>
    /// <returns></returns>
    object Get(string key);
    /// <summary>
    /// Return the property value as the intended type. There is no validation to check for invalid casting.
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="key"></param>
    /// <returns></returns>
    T Get<T>(string key) where T : class;
}
