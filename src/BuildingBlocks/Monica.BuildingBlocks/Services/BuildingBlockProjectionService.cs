using Monica.Core.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.ApplicationModel.Abstractions;
using Monica.BuildingBlocks.Services.Support;
using Monica.Core.ApplicationRoles;
using Monica.Modules;
using Monica.Core;
using Monica.BuildingBlocks.Abstractions;
using Monica.BuildingBlocks.Models;

namespace Monica.BuildingBlocks.Services;

internal sealed class BuildingBlockProjectionService(
    IBuildingBlockCatalog catalog,
    IMonicaApplicationOptions applicationOptions,
    IBuildingBlockRequirementLinkResolver requirementLinkResolver,
    ILogger<BuildingBlockProjectionService> logger,
    IApplicationModel? applicationModel = null,
    IRoleHealthStateProvider? roleHealth = null,
    IOptions<ModuleBuildingBlocksOption>? options = null)
{
    internal List<BuildingBlockSummary> GetAll()
    {
        var units = catalog.GetAll();
        return Capture(units).Summaries.Values
            .OrderBy(unit => unit.Kind)
            .ThenBy(unit => unit.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal BuildingBlockDashboardSnapshot GetDashboard()
    {
        var units = catalog.GetAll();
        var capture = Capture(units);
        var summaries = capture.Summaries;
        var totalUnits = units.Count;

        return new BuildingBlockDashboardSnapshot
        {
            Service = CreateServiceIdentity(capture.Health),
            CapturedAt = DateTimeOffset.UtcNow,
            Blocks = summaries.Values.ToArray(),
            Roles = capture.Health?.Roles ?? [],
            TotalBuildingBlocks = totalUnits,
            DistinctKinds = units.Select(unit => unit.Kind).Distinct().Count(),
            Coverage =
            [
                CreateCoverageMetric(
                    BuildingBlockCoverageKind.Metadata,
                    units.Count(unit => unit.HasExplicitMetadata),
                    totalUnits),
                CreateCoverageMetric(
                    BuildingBlockCoverageKind.Description,
                    units.Count(unit => !string.IsNullOrWhiteSpace(unit.Description)),
                    totalUnits),
                CreateCoverageMetric(
                    BuildingBlockCoverageKind.Ownership,
                    units.Count(unit => !string.IsNullOrWhiteSpace(unit.Owner)),
                    totalUnits),
                CreateCoverageMetric(
                    BuildingBlockCoverageKind.Requirements,
                    units.Count(unit => unit.RequirementIds.Count != 0),
                    totalUnits)
            ],
            Kinds = units
                .GroupBy(unit => unit.Kind)
                .Select(group => new BuildingBlockKindStatistics
                {
                    Kind = group.Key,
                    Count = group.Count(),
                    Percentage = CalculatePercentage(group.Count(), totalUnits) ?? 0m
                })
                .OrderByDescending(statistics => statistics.Count)
                .ThenBy(statistics => statistics.Kind)
                .ToList(),
            Dependencies = new BuildingBlockDependencyStatistics
            {
                EdgeCount = summaries.Values.Sum(unit => unit.Dependencies.Count),
                IsolatedBuildingBlockCount = summaries.Values.Count(unit =>
                    unit.Dependencies.Count == 0 && unit.DependedByCount == 0)
            },
            Alerts = CreateAlertStatistics(units),
            CoverageGaps = units
                .Select(unit => CreateCoverageGap(unit, summaries[unit.Key]))
                .Where(gap => gap.MissingCoverage.Count != 0 || gap.BuildingBlock.Alerts.Count != 0)
                .OrderByDescending(gap => gap.BuildingBlock.Alerts.Any(alert => alert.Level == EAlertLevel.Error))
                .ThenByDescending(gap => gap.BuildingBlock.Alerts.Any(alert => alert.Level == EAlertLevel.Warning))
                .ThenByDescending(gap => gap.MissingCoverage.Count)
                .ThenBy(gap => gap.BuildingBlock.Title, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    internal async Task<BuildingBlockDetail> GetDetailAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        if (catalog.FindByFullName(key) is not { } unit)
        {
            throw new KeyNotFoundException($"Building block '{key}' was not found in the current host's catalog.");
        }

        var units = catalog.GetAll();
        var summaries = Capture(units).Summaries;

        return new BuildingBlockDetail
        {
            Summary = summaries[unit.Key],
            Dependents = summaries.Values
                .Select(candidate => (Block: candidate, Edge: candidate.Dependencies.FirstOrDefault(edge => edge.Key == key)))
                .Where(candidate => candidate.Edge is not null)
                .Select(candidate => new BuildingBlockReference
                {
                    Key = candidate.Block.Key,
                    Title = candidate.Block.Title,
                    Kind = candidate.Block.Kind,
                    Invocations = candidate.Edge!.Invocations
                })
                .OrderBy(reference => reference.Title, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Requirements = await ResolveRequirementsAsync(unit.RequirementIds, cancellationToken),
            Methods = unit.Methods
                .Select(method => new BuildingBlockMethodSummary
                {
                    Name = method.MethodName,
                    Signature = method.MethodSignature,
                    RequirementIds = method.RequirementIds,
                    Description = Normalize(method.Description),
                    IsStatic = method.MethodInfo.IsStatic,
                    IsVirtual = method.MethodInfo.IsVirtual,
                    IsAbstract = method.MethodInfo.IsAbstract,
                    IsAsync = IsTaskLike(method.MethodInfo.ReturnType)
                })
                .OrderBy(method => method.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(method => method.Signature, StringComparer.Ordinal)
                .ToList(),
            ConstructorParameters = unit.ConstructorParameterTypes
                .Select(parameterType => parameterType.GetCleanName())
                .ToList(),
            Configuration = CreateConfigurationDetail(unit)
        };
    }

    internal List<BuildingBlockDomainEventInfo> GetDomainEvents()
    {
        var units = catalog.GetAll();
        var summaries = Capture(units).Summaries;

        return catalog.GetAll<DomainEventBuildingBlock>()
            .Select(unit => new BuildingBlockDomainEventInfo
            {
                EventKey = unit.Key,
                Info = summaries[unit.Key],
                Structure = unit.GetStructure()
            })
            .ToList();
    }

    internal BuildingBlockServiceIdentity CreateServiceIdentity(RoleHealthSnapshot? health = null)
    {
        var projectName = Normalize(applicationOptions.ProjectName) ?? "Unknown";
        return new BuildingBlockServiceIdentity
        {
            ProjectName = projectName,
            AppId = applicationModel?.AppId ?? Normalize(applicationOptions.AppId) ?? projectName,
            AppName = applicationModel?.Deployment.AppName ?? Normalize(applicationOptions.AppName) ?? projectName,
            AppVersion = Normalize(applicationOptions.AppVersion),
            DomainName = Normalize(applicationOptions.DomainName),
            DeploymentScope = health?.DeploymentScope
        };
    }

    private async Task<List<BuildingBlockRequirementReference>> ResolveRequirementsAsync(
        IReadOnlyList<string> requirementIds,
        CancellationToken cancellationToken)
    {
        var references = new List<BuildingBlockRequirementReference>(requirementIds.Count);
        foreach (var requirementId in requirementIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BuildingBlockRequirementLink? link = null;

            try
            {
                link = await requirementLinkResolver.ResolveAsync(requirementId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    exception,
                    "Failed to resolve requirement {RequirementId} for building-block detail navigation.",
                    requirementId);
            }

            var safeHref = NormalizeSafeHref(link?.Href);
            if (link is not null && safeHref is null)
            {
                logger.LogWarning(
                    "Requirement resolver returned an unsafe or invalid link for {RequirementId}: {RequirementHref}",
                    requirementId,
                    link.Href);
            }

            references.Add(new BuildingBlockRequirementReference
            {
                Id = requirementId,
                Title = Normalize(link?.Title) ?? requirementId,
                Href = safeHref
            });
        }

        return references;
    }

    private BuildingBlockSummary CreateSummary(BuildingBlock unit, BuildingBlockRuntimeProjection runtime, BuildingBlockStructuralOwnership structure,
        BuildingBlockRuntimePosture posture, IReadOnlyList<BuildingBlockReference> dependencies, int dependedByCount)
    {
        var selectedTag = options?.Value.PrimaryTagSelector?.Invoke(unit);
        return new BuildingBlockSummary
        {
            Key = unit.Key,
            Title = unit.Title,
            Description = Normalize(unit.Description),
            Owner = Normalize(unit.Owner),
            Tags = unit.Tags.ToList(),
            PrimaryTag = unit.Tags.FirstOrDefault(tag =>
                string.Equals(tag, selectedTag, StringComparison.OrdinalIgnoreCase)) ?? unit.Tags.FirstOrDefault(),
            Structure = structure,
            Exposure = runtime.Exposure(unit.ClrType),
            Runtime = posture,
            Kind = unit.Kind,
            ExecutionPoints = unit.ExecutionPoints.ToList(),
            HasExplicitMetadata = unit.HasExplicitMetadata,
            RequirementCount = unit.RequirementIds.Count,
            MethodCount = unit.Methods.Count,
            Dependencies = dependencies,
            DependedByCount = dependedByCount,
            Alerts = unit.Alerts.Select(CloneAlert).ToList()
        };
    }

    private static BuildingBlockReference CreateReference(BuildingBlock unit, IReadOnlyList<BuildingBlockInvocation>? invocations = null)
    {
        return new BuildingBlockReference
        {
            Key = unit.Key,
            Title = unit.Title,
            Kind = unit.Kind,
            Invocations = invocations ?? []
        };
    }

    private static BuildingBlockAlert CloneAlert(BuildingBlockAlert alert)
    {
        return new BuildingBlockAlert
        {
            Level = alert.Level,
            Message = alert.Message,
            Source = alert.Source,
            CreatedAt = alert.CreatedAt
        };
    }

    private (Dictionary<string, BuildingBlockSummary> Summaries, RoleHealthSnapshot? Health) Capture(
        IReadOnlyList<BuildingBlock> units)
    {
        var health = applicationModel is null ? null : roleHealth?.GetSnapshot(includeCandidateValidation: false);
        var runtime = new BuildingBlockRuntimeProjection(applicationModel, health);
        var records = units.ToDictionary(unit => unit.Key, StringComparer.Ordinal);
        var structures = units.ToDictionary(unit => unit.Key, unit => runtime.Structure(unit.ClrType, unit.Kind), StringComparer.Ordinal);
        var edges = units.ToDictionary(unit => unit.Key, unit => unit.Dependencies.ToDictionary(
            target => target.Key, _ => new List<BuildingBlockInvocation>(), StringComparer.Ordinal), StringComparer.Ordinal);
        if (applicationModel is not null)
        {
            foreach (var operation in applicationModel.Operations.Values)
            {
                if (operation.ContractMethod?.DeclaringType?.FullName is { } contract
                    && operation.Binding?.ImplementationType.FullName is { } implementation
                    && edges.TryGetValue(contract, out var outgoing) && records.ContainsKey(implementation))
                    outgoing.TryAdd(implementation, []);
            }

            foreach (var dependency in applicationModel.Dependencies)
            {
                if (!structures.TryGetValue(dependency.SourceTypeName, out var source)
                    || source.AssemblyName != dependency.SourceAssemblyName)
                    continue;

                var operation = applicationModel.Operations[dependency.OperationId];
                var target = operation.ContractMethod?.DeclaringType?.FullName ?? operation.Binding!.ImplementationType.FullName!;
                if (!records.ContainsKey(target) || target == dependency.SourceTypeName)
                    continue;

                var outgoing = edges[dependency.SourceTypeName];
                if (!outgoing.TryGetValue(target, out var invocations))
                    outgoing.Add(target, invocations = []);
                invocations.Add(runtime.Invocation(source, operation));
            }
        }

        var incoming = edges.Values.SelectMany(edge => edge.Keys).CountBy(key => key, StringComparer.Ordinal)
            .ToDictionary(StringComparer.Ordinal);
        var summaries = units.ToDictionary(unit => unit.Key, unit => CreateSummary(unit, runtime, structures[unit.Key],
            runtime.Posture(unit.ClrType, structures[unit.Key]),
            edges[unit.Key].Select(edge => CreateReference(records[edge.Key], edge.Value))
                .OrderBy(reference => reference.Title, StringComparer.OrdinalIgnoreCase).ToArray(),
            incoming.GetValueOrDefault(unit.Key)), StringComparer.Ordinal);
        return (summaries, health);
    }

    private static BuildingBlockCoverageMetric CreateCoverageMetric(
        BuildingBlockCoverageKind kind,
        int covered,
        int total)
    {
        return new BuildingBlockCoverageMetric
        {
            Kind = kind,
            Covered = covered,
            Total = total,
            Percentage = CalculatePercentage(covered, total)
        };
    }

    private static decimal? CalculatePercentage(int count, int total)
    {
        return total == 0 ? null : Math.Round(count * 100m / total, 1, MidpointRounding.AwayFromZero);
    }

    private static BuildingBlockCoverageGap CreateCoverageGap(BuildingBlock unit, BuildingBlockSummary summary)
    {
        var missingCoverage = new List<BuildingBlockCoverageKind>();
        if (!unit.HasExplicitMetadata)
        {
            missingCoverage.Add(BuildingBlockCoverageKind.Metadata);
        }

        if (string.IsNullOrWhiteSpace(unit.Description))
        {
            missingCoverage.Add(BuildingBlockCoverageKind.Description);
        }

        if (string.IsNullOrWhiteSpace(unit.Owner))
        {
            missingCoverage.Add(BuildingBlockCoverageKind.Ownership);
        }

        if (unit.RequirementIds.Count == 0)
        {
            missingCoverage.Add(BuildingBlockCoverageKind.Requirements);
        }

        return new BuildingBlockCoverageGap
        {
            BuildingBlock = summary,
            MissingCoverage = missingCoverage
        };
    }

    private static BuildingBlockAlertStatistics CreateAlertStatistics(IReadOnlyList<BuildingBlock> units)
    {
        var alerts = units.SelectMany(unit => unit.Alerts).ToList();
        return new BuildingBlockAlertStatistics
        {
            InformationCount = alerts.Count(alert => alert.Level == EAlertLevel.Info),
            WarningCount = alerts.Count(alert => alert.Level == EAlertLevel.Warning),
            ErrorCount = alerts.Count(alert => alert.Level == EAlertLevel.Error)
        };
    }

    private static BuildingBlockConfigurationDetail? CreateConfigurationDetail(BuildingBlock unit)
    {
        if (unit is not ConfigurationBuildingBlock configuration)
        {
            return null;
        }

        return new BuildingBlockConfigurationDetail
        {
            DefinitionKey = configuration.DefinitionKey,
            IsOffline = configuration.IsOffline,
            ReloadBehavior = configuration.InferredReloadBehavior,
            Usages = configuration.ConfigurationDependencies
                .Select(item => new BuildingBlockConfigurationUsage
                {
                    BuildingBlock = CreateReference(item.Key),
                    UsageType = item.Value
                })
                .OrderBy(usage => usage.BuildingBlock.Title, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    private static bool IsTaskLike(Type returnType)
    {
        if (typeof(Task).IsAssignableFrom(returnType) || returnType == typeof(ValueTask))
        {
            return true;
        }

        return returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>);
    }

    private static string? NormalizeSafeHref(string? href)
    {
        if (Normalize(href) is not { } normalized
            || !Uri.TryCreate(normalized, UriKind.RelativeOrAbsolute, out var uri))
        {
            return null;
        }

        if (!uri.IsAbsoluteUri)
        {
            return normalized.StartsWith("//", StringComparison.Ordinal) ? null : normalized;
        }

        return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
               || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            ? normalized
            : null;
    }

    private static string? Normalize(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
