using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;

namespace Monica.Configuration.Services.Support;

/// <summary>Projects validation results without attaching values to object-code or actual-instance failures.</summary>
internal static class ConfigurationValidationReportFactory
{
    internal static ConfigurationValidationReport Create(ConfigurationDefinition definition,
        ConfigurationCompleteValidationResult result, IConfigurationSourceInspector? sourceInspector = null)
    {
        return new ConfigurationValidationReport
        {
            Coverage = result.Coverage,
            Scope = result.Scope,
            ValidationRevision = result.ValidationRevision,
            DefinitionReports = Array.AsReadOnly<ConfigurationValidationDefinitionReport>([new()
            {
                DefinitionKey = definition.DefinitionKey,
                Coverage = result.Coverage,
                Scope = result.Scope,
                ValidationRevision = result.ValidationRevision,
                IsSchemaValid = result.IsSchemaValid,
                IsValid = result.IsValid
            }]),
            Issues = Array.AsReadOnly(result.Issues.Select(issue => ToRuntimeIssue(definition, issue, sourceInspector,
                result.Scope == ConfigurationValidationScope.ActualOptions)).ToArray())
        };
    }

    internal static ConfigurationRuntimeValidationIssue ToRuntimeIssue(ConfigurationDefinition definition,
        ConfigurationValueValidationIssue issue, IConfigurationSourceInspector? inspector = null, bool actualOptions = false)
    {
        var sensitive = issue.IsSensitive || ConfigurationSchemaNavigator.IsSensitivePath(definition.Root, issue.LogicalPath);
        var path = SanitizePath(definition.Root, issue.LogicalPath);
        sensitive |= !path.Equals(issue.LogicalPath);
        var scalarSource = !actualOptions && issue.Kind == ConfigurationValidationIssueKind.Schema
            && issue.Node.NodeKind == ConfigurationNodeKind.Scalar && !issue.BlocksProjection && inspector is not null;
        var chain = scalarSource ? inspector!.GetSourceChain(definition, issue.LogicalPath) : new ConfigurationSourceChain
        {
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = issue.LogicalPath,
            ConfigurationPath = issue.Node.ConfigurationPath ?? definition.SectionPath
        };
        IReadOnlyList<LogicalPath> locations = issue.LogicalPaths.Count == 0 ? [issue.LogicalPath] : issue.LogicalPaths;
        var chainPath = SanitizePath(definition.Root, chain.LogicalPath);
        var configurationPath = chainPath.Equals(chain.LogicalPath) ? chain.ConfigurationPath
            : new ConfigurationPathProjector().Project(definition.SectionPath, chainPath);
        return new ConfigurationRuntimeValidationIssue
        {
            DefinitionKey = definition.DefinitionKey,
            DefinitionDisplayName = definition.DisplayName,
            DefinitionCategory = definition.Category,
            LogicalPath = path,
            LogicalPaths = Array.AsReadOnly(locations.Select(location => SanitizePath(definition.Root, location)).ToArray()),
            Kind = issue.Kind,
            NodeDisplayName = issue.Node.RelativePath.Depth == 0 ? definition.DisplayName : issue.Node.DisplayName ?? issue.Node.Name,
            ConfigurationPath = configurationPath,
            Problem = !sensitive ? issue.Message : issue.Kind == ConfigurationValidationIssueKind.Code
                ? "A configuration object rule failed for a sensitive value."
                : "A configuration constraint failed for a sensitive value.",
            EffectiveDisplayValue = scalarSource && !sensitive ? issue.DisplayValue : null,
            IsMissing = issue.IsMissing,
            IsSensitive = sensitive,
            EffectiveSource = scalarSource ? chain.Values.FirstOrDefault(value => value.IsEffective)?.Source : null,
            SourceChain = chain with
            {
                LogicalPath = chainPath,
                ConfigurationPath = configurationPath,
                StartupActualValue = null,
                StartupValues = [],
                Values = Array.AsReadOnly(chain.Values.Select(value => sensitive || value.IsSensitive
                    ? value with { DisplayValue = null } : value).ToArray())
            },
            ValidationRules = Array.AsReadOnly(issue.ValidationRules.Select(rule => rule is AllowedValuesRule allowed
                ? allowed with { Values = Array.AsReadOnly(allowed.Values.ToArray()) }
                : rule).ToArray())
        };
    }

    private static LogicalPath SanitizePath(ConfigurationNodeDefinition root, LogicalPath path)
    {
        var segments = path.Segments.ToArray();
        var parent = LogicalPath.Root;
        for (var i = 0; i < segments.Length; i++)
        {
            if (segments[i] is ListItemKeySegment key)
            {
                var list = ConfigurationSchemaNavigator.ResolveNode(root, parent)?.ListTemplate;
                if (list?.ItemKeyPropertyName is not { } name ||
                    ConfigurationSchemaNavigator.IsSensitivePath(root, parent.Append(key).Append(new PropertySegment(name))))
                    segments[i] = new ListItemKeySegment("<redacted>");
            }
            parent = parent.Append(segments[i]);
        }
        return new LogicalPath(Array.AsReadOnly(segments));
    }
}
