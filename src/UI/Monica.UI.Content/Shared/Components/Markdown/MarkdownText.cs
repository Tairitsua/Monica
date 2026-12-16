using System.Resources;

namespace Monica.UI.Shared.Components.Markdown;

/// <summary>Content has no host localization prerequisite. Culture fallback is handled by .NET.</summary>
internal static class MarkdownText
{
    private static readonly ResourceManager STRINGS = new("Monica.UI.MarkdownStrings", typeof(MarkdownText).Assembly);

    internal static string Get(string key) => STRINGS.GetString(key)!;
}
