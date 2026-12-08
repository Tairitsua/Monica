namespace Monica.AI.KnowledgeBase.Models;

/// <summary>Defines platform-independent logical document paths, independent of physical file names.</summary>
public static class KnowledgeDocumentPathPolicy
{
    /// <summary>
    /// Validates a non-empty, slash-separated relative path and preserves its spelling and case.
    /// Paths may not contain empty or dot segments, segment-boundary whitespace, backslashes, control characters,
    /// unpaired UTF-16 surrogates, or a leading ASCII drive prefix.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not a canonical logical document path.</exception>
    public static string NormalizeRelativePath(string? value, string paramName = "documentPath")
    {
        if (string.IsNullOrEmpty(value)
            || char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1])
            || value[0] == '/' || value[^1] == '/'
            || (value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':'))
        {
            throw InvalidPath(paramName);
        }

        var segmentStart = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch == '/')
            {
                ValidateSegment(value.AsSpan(segmentStart, i - segmentStart), paramName);
                segmentStart = i + 1;
            }
            else if (char.IsHighSurrogate(ch))
            {
                if (++i == value.Length || !char.IsLowSurrogate(value[i]))
                {
                    throw InvalidPath(paramName);
                }
            }
            else if (ch == '\\' || char.IsControl(ch) || char.IsLowSurrogate(ch))
            {
                throw InvalidPath(paramName);
            }
        }

        ValidateSegment(value.AsSpan(segmentStart), paramName);
        return value;
    }

    /// <summary>Validates an uploaded file name as exactly one logical path segment.</summary>
    /// <exception cref="ArgumentException">The value is not a canonical logical file name.</exception>
    public static string NormalizeUploadedFileName(string? value, string paramName = "fileName")
    {
        var path = NormalizeRelativePath(value, paramName);
        if (path.Contains('/'))
        {
            throw new ArgumentException("Uploaded document file name must be a single logical path segment.", paramName);
        }

        return path;
    }

    /// <summary>Returns the logical parent directory, or an empty string for a root-level document.</summary>
    public static string GetDirectoryPath(string path)
    {
        var separator = path.LastIndexOf('/');
        return separator < 0 ? string.Empty : path[..separator];
    }

    /// <summary>Returns the final segment of a logical path.</summary>
    public static string GetFileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    /// <summary>Returns the final segment's extension including the dot, or an empty string if absent.</summary>
    public static string GetExtension(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot > path.LastIndexOf('/') && dot < path.Length - 1 ? path[dot..] : string.Empty;
    }

    private static void ValidateSegment(ReadOnlySpan<char> segment, string paramName)
    {
        if (segment.IsEmpty || segment is "." or ".."
            || char.IsWhiteSpace(segment[0]) || char.IsWhiteSpace(segment[^1]))
        {
            throw InvalidPath(paramName);
        }
    }

    private static ArgumentException InvalidPath(string paramName)
        => new("Document path must be a non-empty, slash-separated relative path without empty or dot segments, " +
               "boundary whitespace, drive prefixes, backslashes, control characters, or unpaired surrogates.", paramName);
}
