namespace Monica.Tool.Extensions;

/// <summary>Bulk insertion for a mutable dictionary.</summary>
public static class IDictionaryExtensions
{
    /// <summary>Copies entries in order. Existing values win unless replacement is explicitly enabled.</summary>
    public static IDictionary<TKey, TValue> AddRange<TKey, TValue>(this IDictionary<TKey, TValue> dict,
        IEnumerable<KeyValuePair<TKey, TValue>> values, bool replaceExisted = false)
    {
        foreach (var (key, value) in values)
        {
            if (replaceExisted || !dict.ContainsKey(key)) dict[key] = value;
        }

        return dict;
    }
}
