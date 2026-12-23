using Microsoft.AspNetCore.Components.Forms;

namespace Monica.AI.UI.KnowledgeBase.Components;

/// <summary>Reads source text for the knowledge inventory. Indexing requires a separate chunker route.</summary>
internal static class KnowledgeSourceFile
{
    internal const int MaxBytes = 10 * 1024 * 1024;
    private static readonly string[] Extensions = [".md", ".markdown", ".txt"];
    internal static string Accept { get; } = string.Join(',', Extensions);

    internal static bool SupportsName(string name) =>
        Extensions.Contains(Path.GetExtension(name.Trim()), StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns null for unsupported files before opening their streams. Read failures propagate.</summary>
    internal static async Task<string?> ReadTextAsync(IBrowserFile file, CancellationToken ct)
    {
        if (!SupportsName(file.Name) || file.ContentType.AsSpan().TrimStart().StartsWith("application/pdf", StringComparison.OrdinalIgnoreCase))
            return null;

        using var input = file.OpenReadStream(MaxBytes, ct);
        using var reader = new StreamReader(input);
        return await reader.ReadToEndAsync(ct);
    }
}
