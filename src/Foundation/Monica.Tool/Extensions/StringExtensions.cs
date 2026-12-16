using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Monica.Tool.Extensions;

/// <summary>Field names, text conversion and string matching for Monica applications.</summary>
public static class StringExtensions
{
    public static readonly string[] DATE_FORMATS = ["yyyy-MM-dd", "yyyyMMdd", "MMdd"];
    public static readonly string[] TIME_FORMATS = ["HHmm", "HH:mm"];

    public static DateOnly? ToDateOnly(this string dateStr)
    {
        if (DateOnly.TryParseExact(dateStr, DATE_FORMATS, CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var outDateOnly))
        {
            return outDateOnly;
        }

        return null;
    }

    public static TimeOnly? ToTimeOnly(this string timeStr)
    {
        if (string.IsNullOrEmpty(timeStr))
        {
            return null;
        }

        if (TimeOnly.TryParseExact(timeStr, TIME_FORMATS, CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var outTime))
        {
            return outTime;
        }

        return null;
    }

    public static DateTime? ToDateTime(this string dateStr)
    {
        if (DateTime.TryParseExact(dateStr, DATE_FORMATS, CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var outDateOnly))
        {
            return outDateOnly;
        }

        return null;
    }

    public static string BeIfNullOrEmpty(this string? obj, params string[] nextValues)
    {
        if (!string.IsNullOrEmpty(obj))
        {
            return obj;
        }

        foreach (var value in nextValues)
        {
            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return string.Empty;
    }

       
    /// <summary>Joins the source in enumeration order.</summary>
    public static string JoinAsString<T>(this IEnumerable<T> source, string separator) =>
        string.Join(separator, source);

    /// <summary>Replaces only the first match. Matching is ordinal by default.</summary>
    public static string ReplaceFirst(this string str, string search, string replace,
        StringComparison comparisonType = StringComparison.Ordinal)
    {
        var start = str.IndexOf(search, comparisonType);
        return start < 0
            ? str
            : string.Concat(str.AsSpan(0, start), replace, str.AsSpan(start + search.Length));
    }

    /// <summary>Returns the last <paramref name="len"/> characters.</summary>
    public static string Right(this string str, int len) => str[^len..];

    /// <summary>
    /// Lowercases the initial word of a Monica field name. Digits and underscores end an acronym
    /// without starting a new word, so API2Response and URLValue become api2Response and urlValue.
    /// </summary>
    public static string ToCamelCase(this string str)
    {
        if (string.IsNullOrEmpty(str) || !char.IsUpper(str[0])) return str;

        var length = 1;
        while (length < str.Length && char.IsUpper(str[length])) length++;

        if (length > 1 && length < str.Length && str[length] is not (' ' or '_') && !char.IsDigit(str[length]))
        {
            length--;
        }

        return string.Create(str.Length, (str, length), static (buffer, state) =>
        {
            state.str.AsSpan(0, state.length).ToLowerInvariant(buffer);
            state.str.AsSpan(state.length).CopyTo(buffer[state.length..]);
        });
    }
    /// <summary>
    /// Convert string to byte array use specific encoding.
    /// </summary>
    /// <param name="str"></param>
    /// <param name="encoding">default is <see cref="Encoding"/>.UTF8</param>
    /// <returns></returns>
    public static byte[] ConvertToBytes(this string str, Encoding? encoding = null)
    {
        return (encoding ?? Encoding.UTF8).GetBytes(str);
    }
    /// <summary>
    /// Convert byte array to string use specific encoding.
    /// </summary>
    /// <param name="bytes"></param>
    /// <param name="encoding">default is <see cref="Encoding"/>.UTF8</param>
    /// <returns></returns>
    public static string ConvertToString(this byte[] bytes, Encoding? encoding = null) =>
        (encoding ?? Encoding.UTF8).GetString(bytes);

    /// <summary>
    /// Convert stream to string.
    /// </summary>
    /// <returns></returns>
    public static string ConvertToString(this Stream stream)
    {
        using var reader = new StreamReader(stream, leaveOpen: true);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="T:System.String" /> class to the value indicated by a specified Unicode character repeated a specified number of times.
    /// </summary>
    /// <param name="c"></param>
    /// <param name="times"></param>
    /// <returns></returns>
    public static string Repeat(this char c, int times) => new(c, times);
    /// <summary>
    /// Initializes a new instance of the <see cref="T:System.String" /> class to the value indicated by a specified string repeated a specified number of times.
    /// </summary>
    /// <param name="str"></param>
    /// <param name="times"></param>
    /// <returns></returns>
    public static string Repeat(this string str, int times)
    {
        ArgumentNullException.ThrowIfNull(str);
        ArgumentOutOfRangeException.ThrowIfNegative(times);
        if (str.Length == 0 || times == 0) return string.Empty;

        var resultLength = checked(str.Length * times);
        return string.Create(resultLength, (Value: str, Count: times), static (destination, state) =>
        {
            for (var index = 0; index < state.Count; index++)
            {
                state.Value.AsSpan().CopyTo(destination[(index * state.Value.Length)..]);
            }
        });
    }
    /// <summary>
    /// Indicates whether the specified string is NOT null or an <see cref="F:System.String.Empty"></see> string.
    /// </summary>
    /// <param name="value">The string to test.</param>
    /// <returns>true if the <paramref name="value">value</paramref> parameter is null or an empty string (""); otherwise, false.</returns>
    public static bool IsNotNullOrEmpty([NotNullWhen(true)] this string? value) => !string.IsNullOrEmpty(value);

    /// <summary>
    /// Indicates whether a specified string is NOT null, empty, or consists only of white-space characters.
    /// </summary>
    /// <param name="value">The string to test.</param>
    /// <returns>true if the <paramref name="value">value</paramref> parameter is null or <see cref="F:System.String.Empty"></see>, or if <paramref name="value">value</paramref> consists exclusively of white-space characters.</returns>
    public static bool IsNotNullOrWhiteSpace([NotNullWhen(true)] this string? value) => !string.IsNullOrWhiteSpace(value);
        
    /// <summary>
    /// Indicates whether the specified string is null or an <see cref="F:System.String.Empty"></see> string.
    /// </summary>
    /// <param name="value">The string to test.</param>
    /// <returns>true if the <paramref name="value">value</paramref> parameter is null or an empty string (""); otherwise, false.</returns>
    public static bool IsNullOrEmpty([NotNullWhen(false)] this string? value) => string.IsNullOrEmpty(value);

    /// <summary>
    /// Indicates whether a specified string is null, empty, or consists only of white-space characters.
    /// </summary>
    /// <param name="value">The string to test.</param>
    /// <returns>true if the <paramref name="value">value</paramref> parameter is null or <see cref="F:System.String.Empty"></see>, or if <paramref name="value">value</paramref> consists exclusively of white-space characters.</returns>
    public static bool IsNullOrWhiteSpace([NotNullWhen(false)] this string? value) => string.IsNullOrWhiteSpace(value);

    /// <summary>
    /// Specifies a collection of all Indexes that the string appears in a certain string (can be used to determine the number of occurrences), if not, a list with count=0 is returned.
    /// </summary>
    /// <param name="source">source string</param>
    /// <param name="value">String to search for</param>
    /// <param name="repeat">Characters that have already appeared can be repeatedly judged (including subsequences)</param>
    /// <returns></returns>
    public static List<int> AllIndexOf(this string? source, string value, bool repeat = false)
    {
        var list = new List<int>();
        ArgumentNullException.ThrowIfNull(value);
        if (source.IsNullOrEmpty() || value.Length == 0) return list;
        var i = 0;
        while (i >= 0 && i < source.Length)
        {
            i = source.IndexOf(value, i, StringComparison.Ordinal);
            if (i < 0) break;
            list.Add(i);
            if (repeat) i++;
            else i += value.Length;
        }
        return list;
    }

    /// <summary>Tests for any matching substring. Matching is ordinal by default.</summary>
    public static bool ContainsAny(this string source, IEnumerable<string> strSet,
        StringComparison comparisonType = StringComparison.Ordinal) =>
        !string.IsNullOrEmpty(source) && strSet.Any(value => source.Contains(value, comparisonType));

    /// <summary>Tests for any matching substring using ordinal comparison.</summary>
    public static bool ContainsAny(this string source, params string[] testStrings) =>
        Array.Exists(testStrings, value => source.Contains(value, StringComparison.Ordinal));

    /// <summary>Tests for any matching suffix using ordinal comparison.</summary>
    public static bool EndsWithAny(this string source, params string[] testStrings) =>
        Array.Exists(testStrings, value => source.EndsWith(value, StringComparison.Ordinal));

    /// <summary>
    /// Filter specific chars from given string.
    /// </summary>
    /// <param name="source"></param>
    /// <param name="charsToRemove"></param>
    /// <returns></returns>
    public static string FilterChars(this string source, params char[] charsToRemove)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(charsToRemove);
        if (source.Length == 0 || charsToRemove.Length == 0) return source;

        var characters = charsToRemove.ToHashSet();
        var retainedCount = source.Count(character => !characters.Contains(character));
        if (retainedCount == source.Length) return source;

        return string.Create(retainedCount, (Source: source, Removed: characters), static (destination, state) =>
        {
            var index = 0;
            foreach (var character in state.Source)
            {
                if (!state.Removed.Contains(character)) destination[index++] = character;
            }
        });
    }

    /// <summary>
    /// Limit string max length to given length.
    /// </summary>
    /// <param name="str"></param>
    /// <param name="maxLength">length bigger than 0</param>
    /// <param name="appendEnd">if exceed max length, this part will append to trimmed string end.</param>
    /// <exception cref="InvalidOperationException"></exception>
    /// <returns>if exceed max length will cut of to match max length.</returns>
    public static string LimitMaxLength(this string str, int maxLength, string appendEnd)
    {
        if (maxLength <= 0) throw new InvalidOperationException($"{nameof(maxLength)} must big than 0");
        return str.Length > maxLength ? str[..maxLength] + appendEnd : str;
    }
    /// <summary>
    /// Limit string max length to given length.
    /// </summary>
    /// <param name="str"></param>
    /// <param name="maxLength">length bigger than 0</param>
    /// <exception cref="InvalidOperationException"></exception>
    /// <returns>if exceed max length will cut of to match max length.</returns>
    public static string LimitMaxLength(this string str, int maxLength)
    {
        if (maxLength <= 0) throw new InvalidOperationException($"{nameof(maxLength)} must big than 0");
        return str.Length > maxLength ? str[..maxLength] : str;
    }

}
