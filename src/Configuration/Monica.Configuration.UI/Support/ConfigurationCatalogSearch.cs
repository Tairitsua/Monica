using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Models;

namespace Monica.Configuration.UI.Support;

/// <summary>Matches catalog identities and schema nodes without reading or exposing sensitive values.</summary>
internal static class ConfigurationCatalogSearch
{
    internal static IReadOnlyList<string> Tokenize(string? query) =>
        (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static IEnumerable<(string Text, bool Match)> Highlight(string text, IReadOnlyList<string> terms)
    {
        var offset = 0;
        while (offset < text.Length)
        {
            var next = text.Length;
            var length = 0;
            foreach (var term in terms)
            {
                if (term.Length == 0) continue;
                var start = text.IndexOf(term, offset, StringComparison.OrdinalIgnoreCase);
                if (start < 0 || start > next || (start == next && term.Length <= length)) continue;
                next = start;
                length = term.Length;
            }

            if (next > offset) yield return (text[offset..next], false);
            if (length > 0) yield return (text.Substring(next, length), true);
            offset = next + length;
        }
    }

    internal static string GetOptionsTypeName(ConfigurationDefinitionSummary definition)
    {
        var typeName = definition.ClrTypeName.Split(',', 2)[0];
        var separator = Math.Max(typeName.LastIndexOf('.'), typeName.LastIndexOf('+'));
        return typeName[(separator + 1)..];
    }

    internal static bool MatchesDefinition(
        ConfigurationDefinitionSummary definition, IReadOnlyList<string> terms, IStringLocalizer<ConfigurationUIResource> localizer)
    {
        var diagnostic = definition.MetadataDiagnostic;
        var haystack = string.Join(' ', definition.DisplayName, definition.DefinitionKey,
            GetOptionsTypeName(definition), definition.ClrTypeName, definition.SectionPath, definition.SchemaHash,
            definition.FromProject, definition.Category, definition.Description, definition.LifecycleState.ToString(),
            localizer[definition.LifecycleState == ConfigurationDefinitionLifecycleState.Retired
                ? "State:Definitions:Retired" : "State:Definitions:Active"].Value,
            ConfigurationDefinitionMetadataDiagnosticFormatter.AvailabilityLabel(definition.Availability, localizer),
            diagnostic is not null
                ? ConfigurationDefinitionMetadataDiagnosticFormatter.IssueLabel(diagnostic.Kind, localizer)
                : !definition.CanManage ? localizer["State:Definitions:MetadataStoreUnavailableForDefinition"].Value : null,
            diagnostic?.Message, diagnostic?.ErrorType);
        return MatchesAll(haystack, terms);
    }

    /// <summary>Searches each non-root node independently; terms may span its identity, description and safe value.</summary>
    internal static IReadOnlyList<ConfigurationNodeSearchMatch> FindNodeMatches(
        ConfigurationDefinition definition, IReadOnlyList<string> terms,
        IReadOnlyList<ConfigurationEffectiveValue>? values = null)
    {
        if (terms.Count == 0) return [];

        var safeValues = values?.Where(value => !value.IsSensitive &&
                !ConfigurationNodes.ContainsSensitiveValue(ConfigurationNodes.Resolve(definition.Root, value.LogicalPath)))
            .ToDictionary(value => value.LogicalPath);
        var matches = new List<ConfigurationNodeSearchMatch>();
        foreach (var node in ConfigurationNodes.Enumerate(definition.Root).Skip(1))
        {
            var path = node.RelativePath.ToCanonicalString();
            var direct = string.Join(' ', node.Name, node.DisplayName, path);
            var metadata = string.Join(' ', direct, node.Description);
            var directHit = MatchesAll(direct, terms);
            var metadataHit = directHit || MatchesAll(metadata, terms);
            var descriptionHit = !directHit && metadataHit;

            // Composite snapshots are searchable only if the entire schema subtree is non-sensitive.
            var value = metadataHit ? null : safeValues?.GetValueOrDefault(node.RelativePath)?.DisplayValue;
            var valueHit = !metadataHit && value is not null && MatchesAll(string.Join(' ', metadata, value), terms);
            if (!metadataHit && !valueHit) continue;

            matches.Add(new ConfigurationNodeSearchMatch
            {
                DefinitionKey = definition.DefinitionKey,
                Node = node,
                DisplayName = string.IsNullOrWhiteSpace(node.DisplayName) ? node.Name : node.DisplayName,
                PathLabel = path,
                Description = node.Description,
                MatchedInDescription = descriptionHit,
                DescriptionSnippet = descriptionHit ? Snippet(node.Description, terms) : null,
                MatchedInValue = valueHit,
                ValueSnippet = valueHit ? Snippet(value, terms) : null
            });
        }
        return matches;
    }

    private static bool MatchesAll(string haystack, IReadOnlyList<string> terms) =>
        terms.All(term => haystack.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static string? Snippet(string? text, IReadOnlyList<string> terms)
    {
        if (text is null) return null;
        foreach (var term in terms)
        {
            var position = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (position < 0) continue;
            var start = Math.Max(0, position - 14);
            var end = Math.Min(text.Length, position + term.Length + 22);
            return (start > 0 ? "…" : "") + text[start..end].Trim() + (end < text.Length ? "…" : "");
        }
        return null;
    }
}
