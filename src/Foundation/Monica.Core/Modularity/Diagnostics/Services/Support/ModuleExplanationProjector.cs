using System.Collections.Immutable;
using Monica.Core.Diagnostics;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Models.Internal;

namespace Monica.Core.Modularity.Diagnostics.Services.Support;

internal static class ModuleExplanationProjector
{
    internal static ModuleExplanation Project(ModuleRegistrationState registration)
    {
        var application = registration.Application;
        var modules = application.Modules;
        var keys = application.Dependencies.ModuleKeysByType;
        var type = registration.ModuleType;
        var assemblyName = type.Assembly.GetName().Name ?? string.Empty;
        var root = modules.HostRoots.FirstOrDefault(entry => entry.ModuleType == type);
        var introduction = registration.FirstIntroduction;
        return new ModuleExplanation
        {
            ModuleId = keys[type].Id,
            TypeName = type.Name,
            FullTypeName = type.GetCleanFullName(),
            AssemblyName = assemblyName,
            Origin = ModuleOriginClassifier.Classify(assemblyName, type.Namespace),
            IsActive = modules.CompiledGraph.IsActive(type),
            Phase = registration.ModulePhase,
            DeclaredAsRoot = root.ModuleType is not null,
            RootRegistrationOwnerTypeName = root.RegistrationOwner?.FullName,
            FirstIntroduction = new(introduction.Kind,
                introduction.SourceModuleType is { } source ? keys[source].Id : null),
            InclusionPath = GetInclusionPath(application, type),
            RequiredBy = [.. modules.CompiledGraph.HardDependents[type].Select(parent => keys[parent].Id)
                .Order(StringComparer.Ordinal)],
            IncludedBy = [.. modules.CompanionIncludes.Where(edge => edge.CompanionModuleType == type)
                .Select(edge => keys[edge.IncluderModuleType].Id).Order(StringComparer.Ordinal)],
            DisabledReason = registration.DisabledReason,
            DisabledChain = [.. GetDisabledChain(registration)],
            Required = [.. registration.RequiredFeatures.Order(StringComparer.Ordinal)],
            Satisfied = [.. registration.SatisfiedFeatures.Order(StringComparer.Ordinal)],
            Missing = [.. registration.GetMissingRequiredFeatures()],
            OptionContributions = [.. registration.GetOptionContributions().Select((entry, index) =>
                new ModuleOptionContribution(
                    entry.ConfiguredBy is { } contributor ? keys[contributor].Id : null,
                    entry.RegistrationOwner?.FullName, entry.ProfileName, index, entry.ConfiguredBy is null))]
        };
    }

    private static IEnumerable<ModuleDisableChainStep> GetDisabledChain(ModuleRegistrationState registration)
    {
        var application = registration.Application;
        var keys = application.Dependencies.ModuleKeysByType;
        while (registration.DisabledReason is { } reason)
        {
            yield return new(keys[registration.ModuleType].Id, reason);
            if (registration.DisabledByModuleType is not { } dependency) yield break;
            registration = application.Modules.Registrations[dependency];
        }
    }

    internal static ImmutableArray<ModuleInclusionStep> GetInclusionPath(MonicaApplication application, Type target)
    {
        var modules = application.Modules;
        var keys = application.Dependencies.ModuleKeysByType;
        if (modules.HostRoots.Any(root => root.ModuleType == target))
            return [new(ModuleIntroductionKind.HostRoot, keys[target].Id)];

        // Mark on enqueue. A companion may require its includer, and diamonds need only one predecessor.
        var via = new Dictionary<Type, ModuleIntroduction>();
        var pending = new Queue<Type>();
        void Visit(Type type, ModuleIntroduction introduction)
        {
            if (via.TryAdd(type, introduction)) pending.Enqueue(type);
        }

        foreach (var (root, _) in modules.HostRoots)
            Visit(root, new(ModuleIntroductionKind.HostRoot, null));

        // Break equal-length ties by root declaration order, then Require before Include and ordinal ID.
        while (!via.ContainsKey(target) && pending.TryDequeue(out var source))
        {
            foreach (var dependency in modules.CompiledGraph.HardDependencies[source]
                         .OrderBy(type => keys[type].Id, StringComparer.Ordinal))
                Visit(dependency, new(ModuleIntroductionKind.Require, source));

            foreach (var companion in modules.CompanionIncludes.Where(edge => edge.IncluderModuleType == source)
                         .Select(edge => edge.CompanionModuleType).OrderBy(type => keys[type].Id, StringComparer.Ordinal))
                Visit(companion, new(ModuleIntroductionKind.Include, source));
        }

        var path = ImmutableArray.CreateBuilder<ModuleInclusionStep>();
        for (Type? current = target; current is not null; current = via[current].SourceModuleType)
            path.Add(new(via[current].Kind, keys[current].Id));
        path.Reverse();
        return path.ToImmutable();
    }
}
