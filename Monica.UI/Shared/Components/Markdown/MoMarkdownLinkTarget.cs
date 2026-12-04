using System.Text.RegularExpressions;

namespace Monica.UI.Shared.Components.Markdown;

/// <summary>
/// Decides whether a Markdown link destination may become a navigable link.
/// </summary>
/// <remarks>
/// A relative reference or an absolute HTTP(S) URI is allowed and every other scheme is refused, so content
/// from an untrusted source cannot turn a link into script execution or an external handler invocation.
/// The destination is judged the way a browser reads it: tab and newline characters are ignored anywhere,
/// and C0 controls and spaces are ignored at both ends of the scheme.
/// </remarks>
public static partial class MoMarkdownLinkTarget
{
    private static readonly char[] C0ControlOrSpace = [.. Enumerable.Range(0, 0x21).Select(static value => (char)value)];

    // A scheme starts with an ASCII letter and continues with letters, digits, "+", "." or "-".
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]*(?=:)", RegexOptions.CultureInvariant)]
    private static partial Regex Scheme();

    /// <summary>
    /// Determines whether <paramref name="url"/> may be used as the destination of a rendered link.
    /// </summary>
    /// <param name="url">The link destination as parsed from the Markdown source.</param>
    /// <returns>
    /// <see langword="true"/> when the destination is empty, a relative reference or an absolute HTTP(S) URI;
    /// <see langword="false"/> for any other scheme.
    /// </returns>
    public static bool IsAllowed(string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return true;
        }

        // A browser removes tab and newline characters anywhere in a URL and trims C0 controls and spaces from
        // both ends before reading the scheme, so the destination is judged after the same cleanup.
        var normalized = url.Replace("\t", string.Empty)
            .Replace("\n", string.Empty)
            .Replace("\r", string.Empty)
            .Trim(C0ControlOrSpace);
        var scheme = Scheme().Match(normalized);

        return !scheme.Success
               || scheme.Value.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
               || scheme.Value.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }
}
