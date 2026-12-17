using System.Collections.Immutable;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.Core.Execution.Abstractions;
using Monica.Core.Execution.Facades;
using Monica.Core.Execution.Models;
using Monica.Core.Execution;
using Monica.Core.Modularity.Models;
using Monica.Core.UI.Localization;
using Monica.Core.UI.UIExecutionPipeline.State;
using Monica.Modules;
using Monica.Testing.Authorization;
using Monica.Testing.Localization;
using Monica.UI.Hosting;
using Monica.UI.Localization;
using Monica.UI.Shared.Components.Dialogs;

namespace Test.Monica.UI.ExecutionPipeline;

internal sealed class ExecutionPipelineUiTestContext : BunitContext
{
    internal ExecutionPipelineUiTestContext(ExecutionPipelineCatalogSnapshot snapshot)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddScoped<UIBrowserLifetime>();
        Services.AddScoped<MoNotifications>();
        Services.AddSingleton<IStringLocalizer<SharedResource>, EchoStringLocalizer<SharedResource>>();
        Services.AddOptions<global::Monica.Modules.ModuleUIConsoleOption>();
        Services.AddOptions<global::Monica.Modules.ModuleClockOption>();
        Services.AddSingleton<global::Monica.UI.Shared.Services.MoTimeFormatter>();
        Services.AddSingleton<IStringLocalizer<ExecutionPipelineResource>, EchoStringLocalizer<ExecutionPipelineResource>>();
        Services.AddSingleton<IExecutionPipelineCatalog>(new StubExecutionPipelineCatalog(snapshot));
        Services.AddSingleton(serviceProvider => new ExecutionPipelineCatalogFacade(
            TestPermissions.AllowAll(),
            serviceProvider.GetRequiredService<IExecutionPipelineCatalog>(),
            NullLogger<ExecutionPipelineCatalogFacade>.Instance));
        Services.AddScoped<ExecutionPipelinePageState>();
        SetRendererInfo(new RendererInfo("Server", true));
    }

    internal static ExecutionPipelineCatalogSnapshot CreateSnapshot(
        IReadOnlyList<ExecutionPipelinePlanSnapshot>? plans = null,
        IReadOnlyList<ExecutionBehaviorRegistrationSnapshot>? registrations = null)
    {
        return new ExecutionPipelineCatalogSnapshot(
            DateTimeOffset.Parse("2026-07-29T00:00:00Z"),
            registrations?.ToImmutableArray() ?? [],
            plans?.ToImmutableArray() ?? []);
    }

    internal static ExecutionPipelinePlanSnapshot CreatePlan(
        string name,
        ExecutionPipelinePlanStatus status = ExecutionPipelinePlanStatus.Ready,
        bool isBusinessOperation = true,
        IReadOnlyList<ExecutionPipelineAppliedBehaviorSnapshot>? behaviors = null,
        ExecutionPipelinePlanErrorSnapshot? error = null)
    {
        var operationKey = $"operation:{name}";
        var planKey = $"plan:{name}";
        return new ExecutionPipelinePlanSnapshot(
            new ExecutionPlanId($"plan_{name}"),
            status,
            DateTimeOffset.Parse("2026-07-29T00:00:00Z"),
            status == ExecutionPipelinePlanStatus.Building
                ? null
                : DateTimeOffset.Parse("2026-07-29T00:00:01Z"),
            new ExecutionDescriptorSnapshot(
                new ExecutionOperationId($"op_{name}"),
                ApplicationExecutionPoints.Operation,
                Type("Example.Component"),
                Type("Example.Contract"),
                new ExecutionMethodSnapshot(
                    name,
                    $"Example.Component.{name}() → Example.Result",
                    new ExecutionMethodDiagnosticsSnapshot($"Example.Component, Example.Assembly.{name}()")),
                Type("Example.Input"),
                Type("Example.Result"),
                isBusinessOperation,
                ExecutionTransactionMode.Automatic,
                new ExecutionOperationDiagnosticsSnapshot(operationKey)),
            behaviors?.ToImmutableArray() ?? [],
            error,
            new ExecutionPlanDiagnosticsSnapshot(planKey));
    }

    internal static ExecutionPipelineAppliedBehaviorSnapshot CreateBehavior(
        int position,
        string name,
        int order)
    {
        return new ExecutionPipelineAppliedBehaviorSnapshot(
            position,
            Type($"Example.{name}<,>"),
            Type($"Example.{name}<Example.Input, Example.Result>"),
            order,
            ServiceLifetime.Scoped,
            ModuleKey.FromModuleType(typeof(ModuleExecutionPipeline)));
    }

    internal static ExecutionBehaviorRegistrationSnapshot CreateRegistration(
        string name,
        int order)
    {
        return new ExecutionBehaviorRegistrationSnapshot(
            Type($"Example.{name}<,>"),
            order,
            ServiceLifetime.Scoped,
            ModuleKey.FromModuleType(typeof(ModuleExecutionPipeline)),
            IsOpenGeneric: true,
            HasDescriptorFilter: true);
    }

    private static ExecutionTypeSnapshot Type(string name) => new(
        name,
        name,
        "Example.Assembly",
        new ExecutionTypeDiagnosticsSnapshot(
            $"{name}, Example.Assembly, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"));

    private sealed class StubExecutionPipelineCatalog(ExecutionPipelineCatalogSnapshot snapshot)
        : IExecutionPipelineCatalog
    {
        public ExecutionPipelineCatalogSnapshot GetSnapshot() => snapshot;

        public ExecutionPipelinePlanSnapshot InspectPlan(ExecutionDescriptor descriptor) =>
            throw new NotSupportedException();
    }
}
