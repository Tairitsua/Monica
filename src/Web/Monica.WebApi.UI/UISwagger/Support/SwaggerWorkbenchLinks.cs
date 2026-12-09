namespace Monica.WebApi.UI.UISwagger.Support;

/// <summary>Resolves workbench links at the mounted application root, without permitting executable URI schemes.</summary>
internal static class SwaggerWorkbenchLinks
{
    public static string? Resolve(string applicationBase, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var value = path.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
            return absolute.AbsoluteUri;
        if (value.Contains(':') || value.Contains('\\') || value.StartsWith("//", StringComparison.Ordinal))
            return null;
        if (value.StartsWith("~/", StringComparison.Ordinal)) value = value[2..];
        var root = new Uri(applicationBase);
        var resolved = new Uri(root, value.TrimStart('/'));
        return root.IsBaseOf(resolved) ? resolved.AbsoluteUri : null;
    }
}

