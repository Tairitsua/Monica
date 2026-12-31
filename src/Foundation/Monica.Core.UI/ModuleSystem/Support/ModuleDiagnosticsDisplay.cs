using Microsoft.Extensions.Localization;
using System.Globalization;
using System.Reflection.Metadata;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Models;
using Monica.Core.UI.Localization;

namespace Monica.Core.UI.ModuleSystem.Support;

internal static class ModuleDiagnosticsDisplay
{
    internal static string Duration(double milliseconds) => milliseconds switch
    {
        0 => "0 ms",
        < 0.01 => "<0.01 ms",
        < 10 => string.Create(CultureInfo.InvariantCulture, $"{milliseconds:F2} ms"),
        < 1_000 => string.Create(CultureInfo.InvariantCulture, $"{milliseconds:F1} ms"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{milliseconds / 1_000:F2} s")
    };

    internal static string ExactMilliseconds(double milliseconds) =>
        string.Create(CultureInfo.InvariantCulture, $"{milliseconds:F4} ms");

    internal static string Phase(ModulePhase phase, IStringLocalizer<ModuleSystemResource> localizer) =>
        localizer[$"Enums:Phase:{phase}"];

    internal static string Stage(ModuleSystemStage stage, IStringLocalizer<ModuleSystemResource> localizer) =>
        localizer[$"Enums:Stage:{stage}"];

    internal static string Callback(ModuleCallbackKind kind, IStringLocalizer<ModuleSystemResource> localizer) =>
        localizer[$"Enums:Callback:{kind}"];

    internal static string WorkName(ModuleDiagnosticsTraceSpan span, IStringLocalizer<ModuleSystemResource> localizer) =>
        string.IsNullOrWhiteSpace(span.Name) || span.Name.StartsWith("startup-work-", StringComparison.Ordinal)
            ? localizer["Workbench:Timing:UnnamedWork"]
            : span.Name;

    internal static string ActivationReason(ResourceActivationObservation resource, IStringLocalizer<ModuleSystemResource> localizer) =>
        resource.ReasonCode is { } code ? localizer[$"Workbench:Resources:Reasons:{code}"] : resource.Reason;

    internal static string QueryScope(
        TypeDiscoveryQueryCriteria criteria, IStringLocalizer<ModuleSystemResource> localizer, bool fullNames)
    {
        if (criteria.Kind is TypeDiscoveryCriterionKind.Conjunction or TypeDiscoveryCriterionKind.Disjunction)
        {
            var separator = localizer[criteria.Kind == TypeDiscoveryCriterionKind.Conjunction
                ? "Workbench:Discovery:Criteria:And" : "Workbench:Discovery:Criteria:Or"].Value;
            return "(" + string.Join(separator, criteria.Operands.Select(operand => QueryScope(operand, localizer, fullNames))) + ")";
        }
        if (criteria.Kind == TypeDiscoveryCriterionKind.Negated)
            return localizer["Workbench:Discovery:Criteria:Negated", QueryScope(criteria.Operands[0], localizer, fullNames)];

        var label = $"Workbench:Discovery:Criteria:{criteria.Kind}";
        if (criteria.TypeName is not { } name) return localizer[label];
        return localizer[label, TypeName.TryParse(name, out var type) ? FormatQueryType(type, fullNames) : name];
    }

    // Captures contain reflection names only. Parse their structure without loading assemblies into the host.
    private static string FormatQueryType(TypeName type, bool fullNames)
    {
        if (type.IsArray || type.IsPointer || type.IsByRef)
        {
            var suffix = type.IsPointer ? "*" : type.IsByRef ? "&" : type.IsSZArray ? "[]"
                : type.GetArrayRank() == 1 ? "[*]" : $"[{new string(',', type.GetArrayRank() - 1)}]";
            return FormatQueryType(type.GetElementType(), fullNames) + suffix;
        }

        var definition = type.IsConstructedGenericType ? type.GetGenericTypeDefinition() : type;
        var parts = definition.FullName.Split('+');
        if (!fullNames) parts[0] = parts[0][(parts[0].LastIndexOf('.') + 1)..];

        // The CLR stores arguments for outer and nested types together, in declaring order.
        var arguments = type.GetGenericArguments();
        var offset = 0;
        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            var marker = part.LastIndexOf('`');
            if (marker < 0 || !ushort.TryParse(part.AsSpan(marker + 1), out var arity) || arity == 0) continue;

            var names = arguments.IsEmpty ? new string(',', arity - 1)
                : string.Join(", ", arguments.Skip(offset).Take(arity).Select(argument => FormatQueryType(argument, fullNames)));
            parts[index] = $"{part[..marker]}<{names}>";
            offset += arity;
        }
        return string.Join('.', parts);
    }

    internal static ModuleDiagnosticsTraceDisplay TraceSpan(
        ModuleDiagnosticsTraceSpan span,
        ModuleDiagnosticsSnapshot snapshot,
        IStringLocalizer<ModuleSystemResource> localizer)
    {
        ArgumentNullException.ThrowIfNull(span);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(localizer);

        var moduleName = span.ModuleKey is { } moduleKey
            ? snapshot.Modules.FirstOrDefault(module => module.ModuleKey == moduleKey)?.TypeName
            : null;
        var category = localizer[$"Enums:TraceKind:{span.Kind}"];
        if (span.Kind == ModuleDiagnosticsTraceSpanKind.SystemStage)
        {
            if (span.SystemStage is { } stage)
                return new(Stage(stage, localizer), localizer[$"Workbench:Timing:Activities:{stage}"]);

            const string webStagePrefix = "ConfigApplicationPipeline_";
            var phaseName = span.Name switch
            {
                "Describe" => "Describe",
                "FinalizeOptions" => "FinalizeOptions",
                "DeclareContracts" => "DeclareContracts",
                "ConfigureBuilder / ConfigureServices" or "ConfigureServices" => "RegisterServices",
                "PostConfigureServices" => "PostConfigureServices",
                string name when name.StartsWith(webStagePrefix, StringComparison.Ordinal) => name[webStagePrefix.Length..],
                "ConfigureEndpoints" => "ConfigureEndpoints",
                _ => "Other"
            };
            return new(localizer[$"Workbench:Timing:Phases:{phaseName}"], category);
        }

        if (span.Kind == ModuleDiagnosticsTraceSpanKind.StartupWork)
            return new(WorkName(span, localizer), moduleName ?? category.Value);
        if (span.Kind == ModuleDiagnosticsTraceSpanKind.StartupBarrier)
            return new(span.Barrier is { } barrier ? localizer[$"Enums:Barrier:{barrier}"] : category, category);

        var activity = span.CallbackKind is { } callback && callback != ModuleCallbackKind.Lifecycle
            ? Callback(callback, localizer) : null;
        var phase = span.ModulePhase is { } modulePhase ? Phase(modulePhase, localizer) : category.Value;
        return new(moduleName ?? category.Value, activity is null ? phase : $"{phase} · {activity}");
    }

    internal static string Finding(
        ModuleDiagnosticFinding finding,
        IStringLocalizer<ModuleSystemResource> localizer)
    {
        return finding.Code switch
        {
            ModuleDiagnosticFindingCodes.PERFORMANCE_BUDGET_EXCEEDED => localizer[
                "Findings:PerformanceBudgetExceeded",
                finding.Evidence.PerformanceMetric is { } metric
                    ? localizer[$"Enums:Budget:{metric}"]
                    : localizer["Common:Unknown"],
                Duration(finding.Evidence.ActualDurationMs ?? 0),
                Duration(finding.Evidence.LimitDurationMs ?? 0)],
            ModuleDiagnosticFindingCodes.REGISTRATION_FAILED => localizer[
                "Findings:RegistrationFailed",
                finding.RelatedModules.FirstOrDefault().Value,
                finding.Evidence.ModulePhase is { } phase
                    ? Phase(phase, localizer)
                    : localizer["Common:Unknown"]],
            ModuleDiagnosticFindingCodes.STARTUP_WORK_FAILED => localizer[
                "Findings:StartupWorkFailed",
                finding.RelatedModules.FirstOrDefault().Value],
            ModuleDiagnosticFindingCodes.STARTUP_WORK_COMMIT_FAILED => localizer[
                "Findings:StartupWorkCommitFailed",
                finding.RelatedModules.FirstOrDefault().Value,
                finding.Evidence.ModulePhase is { } phase
                    ? Phase(phase, localizer)
                    : localizer["Common:Unknown"]],
            ModuleDiagnosticFindingCodes.COMPOSITION_FAILED => localizer["Findings:CompositionFailed"],
            _ => localizer["Findings:Unknown", finding.Code]
        };
    }

    internal static string FindingTitle(ModuleDiagnosticFinding finding, IStringLocalizer<ModuleSystemResource> localizer) => finding.Code switch
    {
        ModuleDiagnosticFindingCodes.PERFORMANCE_BUDGET_EXCEEDED => localizer[
            "Overview:Findings:BudgetTitle",
            finding.Evidence.PerformanceMetric is { } metric ? localizer[$"Enums:Budget:{metric}"] : localizer["Common:Unknown"]],
        ModuleDiagnosticFindingCodes.REGISTRATION_FAILED => localizer["Overview:Findings:RegistrationFailed"],
        ModuleDiagnosticFindingCodes.STARTUP_WORK_FAILED => localizer["Overview:Findings:StartupWorkFailed"],
        ModuleDiagnosticFindingCodes.STARTUP_WORK_COMMIT_FAILED => localizer["Overview:Findings:StartupWorkCommitFailed"],
        ModuleDiagnosticFindingCodes.COMPOSITION_FAILED => localizer["Overview:Findings:CompositionFailed"],
        _ => localizer["Overview:Findings:Unknown"]
    };

    internal static string FindingEvidence(ModuleDiagnosticFinding finding, IStringLocalizer<ModuleSystemResource> localizer) => finding.Code == ModuleDiagnosticFindingCodes.PERFORMANCE_BUDGET_EXCEEDED
        && finding.Evidence.ActualDurationMs is { } actual
        && finding.Evidence.LimitDurationMs is { } limit
        ? localizer["Overview:Findings:BudgetEvidence", Duration(actual), Duration(limit)]
        : Finding(finding, localizer);
}

internal sealed record ModuleDiagnosticsTraceDisplay(string Primary, string Secondary);
