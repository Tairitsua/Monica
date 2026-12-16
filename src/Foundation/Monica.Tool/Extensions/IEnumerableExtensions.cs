using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Monica.Tool.Extensions;

public static class IEnumerableExtensions
{
    /// <summary>Inserts an item at index zero.</summary>
    public static void AddFirst<T>(this IList<T> source, T item) => source.Insert(0, item);

    /// <summary>Appends an item to the list.</summary>
    public static void AddLast<T>(this IList<T> source, T item) => source.Add(item);

    /// <summary>Returns the first matching index, or -1 if nothing matches.</summary>
    public static int FindIndex<T>(this IList<T> source, Predicate<T> selector)
    {
        for (var index = 0; index < source.Count; index++)
        {
            if (selector(source[index])) return index;
        }

        return -1;
    }

    /// <summary>Invokes the action once for each non-null element.</summary>
    public static void ForEach<T>(this IEnumerable<T> collection, Action<T> action)
    {
        foreach (var item in collection)
        {
            if (item is not null) action(item);
        }
    }

    /// <summary>Uses the collection's own equality rules and returns true only on insertion.</summary>
    public static bool AddIfNotContains<T>(this ICollection<T> source, T item)
    {
        if (source is ISet<T> set) return set.Add(item);
        if (source.Contains(item)) return false;
        source.Add(item);
        return true;
    }

    /// <summary>Applies a deferred filter only when the condition holds.</summary>
    public static IEnumerable<T> WhereIf<T>(this IEnumerable<T> source, bool condition, Func<T, bool> predicate) =>
        condition ? source.Where(predicate) : source;

    /// <summary>
    /// Merge lists into a new list
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="list"></param>
    /// <param name="listToCombine"></param>
    /// <remarks>Concat can be used instead</remarks>
    /// <returns></returns>
    public static List<T> CombineList<T>(this List<T> list, params List<T>?[]? listToCombine)
    {
        var result = new List<T>(list);
        if (listToCombine is null) return result;
        foreach (var items in listToCombine)
        {
            if (items is not null) result.AddRange(items);
        }

        return result;
    }

    /// <summary>Modify item using given action in given collection</summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="collection"></param>
    /// <param name="action"></param>
    public static IEnumerable<T> Doing<T>(this IEnumerable<T> collection, Action<T> action)
    {
        foreach (var obj in collection)
        {
            if (obj == null) continue;
            action(obj);
            yield return obj;
        }
    }

    /// <summary>
    /// 
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="obj"></param>
    /// <param name="action"></param>
    /// <returns></returns>
    public static T DoWith<T>(this T obj, Action<T> action) where T:class
    {
        action(obj);
        return obj;
    }

    /// <summary>
    /// Concatenates the members of a collection, using the specified separator between each member.
    /// </summary>
    /// <param name="separator">The string to use as a separator.separator is included in the returned string only if values has more than one element.</param>
    /// <param name="values">A collection that contains the objects to concatenate.</param>
    /// <typeparam name="T">The type of the members of values.</typeparam>
    /// <returns>A string that consists of the members of <paramref name="values">values</paramref> delimited by the <paramref name="separator">separator</paramref> string. If <paramref name="values">values</paramref> has no members, the method returns <see cref="F:System.String.Empty"></see>.</returns>
    public static string StringJoin<T>(this IEnumerable<T>? values, string separator) =>
        values == null ? string.Empty : string.Join(separator, values);
    /// <summary>
    /// Concatenates the members of a collection, using the specified separator between each member.
    /// </summary>
    /// <param name="separator">The char to use as a separator.separator is included in the returned string only if values has more than one element.</param>
    /// <param name="values">A collection that contains the objects to concatenate.</param>
    /// <typeparam name="T">The type of the members of values.</typeparam>
    /// <returns>A string that consists of the members of <paramref name="values">values</paramref> delimited by the <paramref name="separator">separator</paramref> string. If <paramref name="values">values</paramref> has no members, the method returns <see cref="F:System.String.Empty"></see>.</returns>
    public static string StringJoin<T>(this IEnumerable<T>? values, char separator) =>
        values == null ? string.Empty : string.Join(separator.ToString(), values);

    /// <summary>
    /// Determine whether a collection is null or an empty collection.
    /// <br/>English: Determine whether a collection is null or an empty collection.
    /// </summary>
    /// <param name="collection">specified collection</param>
    /// <returns></returns>
    public static bool IsNullOrEmptySet<T>([NotNullWhen(false)] this IEnumerable<T>? collection)
    {
        return collection switch
        {
            null => true,
            ICollection<T> genericCollection => genericCollection.Count == 0,
            IReadOnlyCollection<T> readOnlyCollection => readOnlyCollection.Count == 0,
            ICollection nonGenericCollection => nonGenericCollection.Count == 0,
            _ => !collection.Any()
        };
    }

    /// <summary>
    /// Determine whether a collection is null or an empty collection.
    /// <br/>English: Determine whether a collection is null or an empty collection.
    /// </summary>
    /// https://docs.microsoft.com/en-us/dotnet/csharp/language-reference/attributes/nullable-analysis
    public static bool IsNullOrEmptySet([NotNullWhen(false)] this IEnumerable? @this)
    {
        if (@this is null) return true;
        if (@this is ICollection collection) return collection.Count == 0;

        var enumerator = @this.GetEnumerator();
        try
        {
            return !enumerator.MoveNext();
        }
        finally
        {
            (enumerator as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// If given value not null, it will add into list, otherwise, ignore the value.
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="list"></param>
    /// <param name="valueToAdd"></param>
    public static void AddIfNotNull<T>(this List<T> list, T? valueToAdd)
    {
        if (valueToAdd == null) return;
        list.Add(valueToAdd);
    }
    /// <summary>
    /// Add into list for specific count of custom values using given function to get. (usually use in initialize list with default value). 
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="list"></param>
    /// <param name="customValueFunc">Add this method return value to add into list.</param>
    /// <param name="count"></param>
    /// <returns></returns>
    public static List<T> AddRepeatValue<T>(this List<T> list, int count, Func<T> customValueFunc)
    {
        for (var i = 0; i < count; i++)
        {
            list.Add(customValueFunc.Invoke());
        }

        return list;
    }
    /// <summary>
    /// Add into list for specific count of custom values. (usually use in initialize list with default value).
    /// <para>Must take attention when use reference type to add into list, because it reference to same object.</para>
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="list"></param>
    /// <param name="customValue">e.g. default(T) Must take attention when use reference type, because it reference to same object.</param>
    /// <param name="count"></param>
    /// <returns></returns>
    public static List<T> AddRepeatValue<T>(this List<T> list, T customValue, int count)
    {
        for (var i = 0; i < count; i++)
        {
            list.Add(customValue);
        }

        return list;
    }
    /// <summary>
    /// Try to get the value of Key through Value (only one key is obtained when multiple values ​​are the same, so it is generally used for one-to-one value and key)
    /// </summary>
    /// <param name="dict"></param>
    /// <param name="value">Predict the values ​​that will be in Dictionary</param>
    /// <param name="key">If value exists, key will be returned</param>
    /// <returns>Returns true and key if successful, false if unsuccessful.</returns>
    public static bool TryGetKey<TKey, TValue>(this IEnumerable<KeyValuePair<TKey, TValue>>? dict, TValue value, out TKey? key)
    {
        key = default;
        if (dict is null) return false;
        foreach (var pair in dict)
        {
            if (EqualityComparer<TValue>.Default.Equals(pair.Value, value))
            {
                key = pair.Key;
                return true;
            }
        }
        return false;
    }
    /// <summary>
    /// Foreach with index.
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="self">Support to iterate null.</param>
    /// <returns></returns>
    public static IEnumerable<(int index, T item)> WithIndex<T>(this IEnumerable<T>? self) => self?.Select((item, index) => (index, item)) ?? [];

    /// <summary>
    /// Take specific item at given index to create a tuple.
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="list"></param>
    /// <param name="index1"></param>
    /// <param name="index2"></param>
    /// <returns></returns>
    public static (T? item1, T? item2) TakeTuple<T>(this IEnumerable<T> list, int index1, int index2)
    {
        ArgumentNullException.ThrowIfNull(list);

        T? item1 = default;
        T? item2 = default;
        var lastIndex = Math.Max(index1, index2);
        if (lastIndex < 0) return (item1, item2);

        var index = 0;
        foreach (var item in list)
        {
            if (index == index1) item1 = item;
            if (index == index2) item2 = item;
            if (index == lastIndex) break;
            index++;
        }

        return (item1, item2);
    }
    /// <summary>Do action for each item in given collection</summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="collection"></param>
    /// <param name="action"></param>
    public static void Do<T>(this IEnumerable<T> collection, Action<T> action)
    {
        foreach (var obj in collection)
        {
            if (obj != null)
                action(obj);
        }
    }

    /// <summary>
    /// Do action asynchronously for each item in given collection
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="collection"></param>
    /// <param name="action"></param>
    public static async Task DoAsync<T>(this IEnumerable<T> collection, Func<T, Task> action)
    {
        foreach (var obj in collection)
        {
            if (obj != null)
                await action(obj);
        }
    }
}
