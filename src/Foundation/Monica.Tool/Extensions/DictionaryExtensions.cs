namespace Monica.Tool.Extensions;

/// <summary>Operations for mutable dictionaries.</summary>
public static class DictionaryExtensions
{
    /// <summary>Creates and stores a value only for a missing key. The caller owns synchronization.</summary>
    public static TValue GetOrAdd<TKey, TValue>(this IDictionary<TKey, TValue> dictionary, TKey key,
        Func<TKey, TValue> factory) where TKey : notnull
    {
        if (dictionary.TryGetValue(key, out var value)) return value;

        value = factory(key);
        dictionary.Add(key, value);
        return value;
    }
}
