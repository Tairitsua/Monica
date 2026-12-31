using System.Text.RegularExpressions;
using Monica.AI.Skills.AgentCapabilities.Models;

namespace Monica.AI.Assistant.UI.Conversation;

/// <summary>Converts transcript references to local inspection links while retaining literal code examples.</summary>
internal static partial class ChatMarkdownCapabilityLinks
{
    private const string FRAGMENT = "#mo-ai-capability-";

    internal static string Render(string text)
    {
        return References().Replace(text, match =>
        {
            if (match.Groups["code"].Success) return match.Value;
            var name = match.Groups["name"].Value.Trim();
            if (name.Length == 0) return match.Value;
            var isSkill = match.Groups["kind"].Value.Equals("skills", StringComparison.OrdinalIgnoreCase);
            var key = AgentCapabilityKey.Create(isSkill ? AgentCapabilityKind.Skill : AgentCapabilityKind.Mcp, name);
            var label = $"{(isSkill ? "skills" : "mcp")}:{name}"
                .Replace("\\", "\\\\", StringComparison.Ordinal).Replace("[", "\\[", StringComparison.Ordinal)
                .Replace("<", "\\<", StringComparison.Ordinal);
            return $"[{label}]({FRAGMENT}{(isSkill ? "skill-" : "mcp-")}{Uri.EscapeDataString(key)})";
        });
    }

    internal static bool IsExternal(string? href, Uri origin) =>
        Uri.TryCreate(href, UriKind.Absolute, out var target) && target.Scheme is "http" or "https" &&
        Uri.Compare(target, origin, UriComponents.SchemeAndServer, UriFormat.Unescaped,
            StringComparison.OrdinalIgnoreCase) != 0;

    internal static string? Read(string href)
    {
        if (!href.StartsWith(FRAGMENT, StringComparison.Ordinal)) return null;
        var target = href.AsSpan(FRAGMENT.Length);
        var separator = target.IndexOf('-');
        if (separator < 0) return null;
        var encoded = target[(separator + 1)..].ToString();
        var key = Uri.UnescapeDataString(encoded);
        return key.StartsWith("Skill:", StringComparison.Ordinal) || key.StartsWith("Mcp:", StringComparison.Ordinal) ? key : null;
    }

    [GeneratedRegex(@"(?<code>(?:\x60{3,}|~{3,})[\s\S]*?(?:\x60{3,}|~{3,})|\x60+[^\r\n]*?\x60+)|(?<!\\)\[\$(?<kind>skills|mcp):(?<name>[^\]\r\n]+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex References();
}
