using System.Collections;
using System.Diagnostics.CodeAnalysis;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using static Monica.Configuration.Models.ConfigurationSensitivity;

namespace Monica.Configuration.Services.Support;

/// <summary>Projects detached evidence without exposing protected values or deployment paths.</summary>
internal static class ConfigurationReadProjection
{
    // Only the editor's detached candidate is redacted. Never mutate an IOptionsMonitor instance.
    internal static void RedactOptions(ConfigurationLocalDefinitionDescriptor local, object value)
    {
        if (IsSensitiveKey(local.Definition.SectionPath) || MustHide(local.Root, value))
            throw new UnauthorizedAccessException("Sensitive configuration read access is required.");

        bool MustHide(ConfigurationObjectNodeDescriptor node, object? current)
        {
            if (current is null) return false;
            if (node.Schema.IsSensitive || IsSensitiveKey(node.Schema.Name)) return true;
            if (node.Schema.NodeKind == ConfigurationNodeKind.Scalar)
                return IsSensitiveValue(current.ToString() ?? "");
            if (node.DictionaryValue is { } entry)
                return ConfigurationObjectMaterializer.ReadDictionaryEntries(local.Definition, current, node.Schema.RelativePath, "editor")
                    .Any(pair => IsSensitiveKey(pair.Key) || MustHide(entry, pair.Value));
            if (node.ListItem is { } item)
                return ((IEnumerable)current).Cast<object?>().Any(element => MustHide(item, element));

            foreach (var child in node.Properties)
            {
                var property = child.Property;
                if (!MustHide(child.Node, property.GetValue(current))) continue;
                if (property.SetMethod is not { IsPublic: true }) return true;
                property.SetValue(current, null);
            }
            return false;
        }
    }

    [return: NotNullIfNotNull(nameof(source))]
    internal static ConfigurationSourceDescriptor? Descriptor(ConfigurationSourceDescriptor? source)
        => source is null or { SourcePath: null, PhysicalPath: null }
            ? source : source with { SourcePath = null, PhysicalPath = null };

    internal static ConfigurationDefinitionState State(ConfigurationDefinitionState state)
    {
        var root = state.Definition.Root;
        var restricted = ContainsSensitive(root) || IsSensitiveKey(state.Definition.SectionPath);
        return state with
        {
            TargetJson = null,
            StartupCandidate = Candidate(state.StartupCandidate, restricted),
            EffectiveValues = state.EffectiveValues.Select(value => Project(value, root)).ToArray()
        };
    }

    internal static ConfigurationEffectiveValue Value(ConfigurationEffectiveValue value, IConfigurationDefinitionRegistry registry)
        => Project(value, registry.TryGet(value.DefinitionKey, out var definition) ? definition!.Root : null);

    private static ConfigurationEffectiveValue Project(ConfigurationEffectiveValue value, ConfigurationNodeDefinition? root)
    {
        var sensitive = value.IsSensitive || Restricted(root, value.LogicalPath, value.ConfigurationPath)
            || IsSensitiveValue(value.DisplayValue ?? "");
        return value with
        {
            IsSensitive = sensitive,
            EffectiveSource = Descriptor(value.EffectiveSource),
            DisplayValue = sensitive ? null : value.DisplayValue,
            SnapshotValue = sensitive ? null : value.SnapshotValue,
            StartupCandidate = Candidate(value.StartupCandidate, sensitive)
        };
    }

    private static ConfigurationStartupCandidate? Candidate(ConfigurationStartupCandidate? candidate, bool sensitive)
        => candidate is null ? null : candidate with
        {
            EffectiveSource = Descriptor(candidate.EffectiveSource),
            DisplayValue = sensitive || IsSensitiveValue(candidate.DisplayValue ?? "") ? null : candidate.DisplayValue,
            ValidationReport = Report(candidate.ValidationReport)
        };

    private static bool Restricted(ConfigurationNodeDefinition? root, LogicalPath path, string? key)
        => root is null || IsSensitiveKey(key ?? "") || ConfigurationSchemaNavigator.IsSensitivePath(root, path)
            || ConfigurationSchemaNavigator.ResolveNode(root, path) is not { } node || ContainsSensitive(node);

    private static bool ContainsSensitive(ConfigurationNodeDefinition node)
        => node.IsSensitive || IsSensitiveKey(node.Name) || node.Children.Any(ContainsSensitive)
            || node.ListTemplate is { } list && ContainsSensitive(list.ItemTemplate)
            || node.DictionaryTemplate is { } dictionary && ContainsSensitive(dictionary.ValueTemplate);

    internal static ConfigurationValueHistory History(ConfigurationValueHistory row, IConfigurationDefinitionRegistry registry)
    {
        // Retired definitions and unknown historical paths have no trustworthy current schema.
        if (registry.TryGet(row.DefinitionKey, out var definition)
            && !Restricted(definition!.Root, row.LogicalPath, row.ConfigurationPath)
            && !IsSensitiveValue(row.NewValue.Json) && !IsSensitiveValue(row.OldValue?.Json ?? "")) return row;
        return row with { OldValue = null, NewValue = ConfigurationStoredValue.Null };
    }

    internal static ConfigurationSourceInventory Inventory(ConfigurationSourceInventory inventory)
        => inventory with
        {
            Source = Descriptor(inventory.Source),
            Items = inventory.Items.Select(InventoryItem).ToArray()
        };

    private static ConfigurationSourceInventoryItem InventoryItem(ConfigurationSourceInventoryItem item)
    {
        var sensitive = item.IsSensitive || !item.IsManagedByMonica
            || IsSensitiveKey(item.ConfigurationPath) || IsSensitiveValue(item.DisplayValue ?? "");
        return item with
        {
            OverridingSource = Descriptor(item.OverridingSource),
            IsSensitive = sensitive,
            DisplayValue = sensitive ? null : item.DisplayValue
        };
    }

    internal static ConfigurationSourceChain Chain(ConfigurationSourceChain chain, IConfigurationDefinitionRegistry registry)
    {
        var root = registry.TryGet(chain.DefinitionKey, out var definition) ? definition!.Root : null;
        var restricted = Restricted(root, chain.LogicalPath, chain.ConfigurationPath);
        ConfigurationSourceValue Source(ConfigurationSourceValue source)
        {
            var sensitive = restricted || source.IsSensitive || IsSensitiveValue(source.DisplayValue ?? "");
            return source with
            {
                Source = Descriptor(source.Source),
                IsSensitive = sensitive,
                DisplayValue = sensitive ? null : source.DisplayValue
            };
        }
        return chain with
        {
            AncestorBarrierSource = Descriptor(chain.AncestorBarrierSource),
            StartupActualValue = chain.StartupActualValue is { } actual ? Project(actual, root) : null,
            StartupValues = chain.StartupValues.Select(Source).ToArray(),
            Values = chain.Values.Select(Source).ToArray()
        };
    }

    // Whole-version documents can contain removed or no-longer-known fields. Keep change metadata only.
    internal static ConfigurationUnifiedVersionSnapshot Version(ConfigurationUnifiedVersionSnapshot version)
        => version with { Definitions = version.Definitions.Select(item => item with { RawJson = null }).ToArray() };

    internal static ConfigurationUnifiedVersionComparison Comparison(ConfigurationUnifiedVersionComparison comparison)
        => comparison with
        {
            Origin = Version(comparison.Origin),
            Target = Version(comparison.Target),
            Changes = comparison.Changes.Select(change => change with { OriginJson = null, TargetJson = null }).ToArray()
        };

    internal static ConfigurationUnifiedVersionApplyPreview Rollback(ConfigurationUnifiedVersionApplyPreview preview)
        => preview with
        {
            Targets = preview.Targets.Select(target => target with { CurrentRawJson = null, TargetRawJson = null }).ToArray(),
            Issues = Issues(preview.Issues)
        };

    internal static ConfigurationReloadStatusReport Reload(ConfigurationReloadStatusReport report)
        => report with { Runtime = report.Runtime with { LastFailureMessage = null } };

    internal static ConfigurationValidationReport Report(ConfigurationValidationReport report)
        => report with { Issues = Issues(report.Issues) };

    internal static IReadOnlyList<ConfigurationValidationIssue> Issues(IReadOnlyList<ConfigurationValidationIssue> issues)
        => issues.Select(issue => issue with { Message = issue.Code.ToString(), Parameters = new() }).ToArray();

    internal static IReadOnlyList<ConfigurationPostCommitIssue> PostCommit(IReadOnlyList<ConfigurationPostCommitIssue> issues)
        => issues.Select(issue => issue with { Detail = string.Empty }).ToArray();

    internal static ConfigurationMutationResult Mutation(ConfigurationMutationResult result) =>
        result with { PostCommitIssues = PostCommit(result.PostCommitIssues) };

    // Nested write outcomes may carry a store exception or a post-commit stack trace, even on success.
    internal static ConfigurationMutationGroupApplyResult Applied(ConfigurationMutationGroupApplyResult result, bool sensitive)
    {
        var failed = result.TargetOutcomes.Any(target => target.ErrorMessage is not null);
        var message = failed ? "A configuration target could not be updated."
            : !sensitive && result.Issues.Count > 0 ? "Configuration validation failed." : result.Message;
        return result with
        {
            Message = message,
            Issues = sensitive ? result.Issues : Issues(result.Issues),
            Outcomes = result.Outcomes.Select(outcome => outcome with
            {
                ErrorMessage = outcome.ErrorMessage is null ? null : message,
                Result = outcome.Result is { } applied ? Mutation(applied) : null
            }).ToArray(),
            TargetOutcomes = result.TargetOutcomes.Select(target => target with
            {
                ErrorMessage = target.ErrorMessage is null ? null : message
            }).ToArray(),
            PostCommitIssues = PostCommit(result.PostCommitIssues)
        };
    }
}
