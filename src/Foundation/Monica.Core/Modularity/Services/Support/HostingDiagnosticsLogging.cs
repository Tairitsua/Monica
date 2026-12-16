using Microsoft.Extensions.Logging;

namespace Monica.Core.Modularity.Services.Support;

/// <summary>Prevents request start and finish events from publishing raw query strings to any host provider.</summary>
internal static class HostingDiagnosticsLogging
{
    private const string CATEGORY = "Microsoft.AspNetCore.Hosting.Diagnostics";

    public static void Apply(LoggerFilterOptions options)
    {
        // A provider-specific rule outranks even an exact shared category rule. Apply the floor to
        // each matching provider, retaining its most specific rule and any custom predicate on reload.
        var matches = options.Rules.Where(rule => Matches(rule.CategoryName))
            .OrderBy(rule => rule.CategoryName?.Length ?? -1)
            .GroupBy(rule => rule.ProviderName)
            .Select(group => group.Last())
            .ToArray();
        var shared = matches.FirstOrDefault(rule => rule.ProviderName is null);
        var minimum = shared?.LogLevel ?? options.MinLevel;
        if (minimum < LogLevel.Warning)
            minimum = LogLevel.Warning;

        // The trailing wildcard also matches an existing full-category wildcard's specificity.
        const string categoryRule = CATEGORY + "*";
        options.Rules.Add(new LoggerFilterRule(null, categoryRule, minimum, shared?.Filter));
        foreach (var rule in matches)
        {
            if (rule.ProviderName is not null)
                options.Rules.Add(new LoggerFilterRule(rule.ProviderName, categoryRule,
                    rule.LogLevel > minimum ? rule.LogLevel : minimum, rule.Filter));
        }
    }

    private static bool Matches(string? category)
    {
        if (category is null) return true;
        var wildcard = category.IndexOf('*');
        return wildcard < 0
            ? CATEGORY.StartsWith(category, StringComparison.OrdinalIgnoreCase)
            : CATEGORY.StartsWith(category[..wildcard], StringComparison.OrdinalIgnoreCase)
              && CATEGORY.EndsWith(category[(wildcard + 1)..], StringComparison.OrdinalIgnoreCase);
    }
}
