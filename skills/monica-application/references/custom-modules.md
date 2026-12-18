# Application-owned modules

Use a module when a technical capability needs its own dependencies, provider choice, options or lifecycle. Keep a handler in its Role and a single ordinary service registration in host composition. A local module needs no package manifest, assigned key or change to Monica.

## Compose a shared capability

Suppose several roles use an existing scoped `ReportExporter` that takes `ITaskProgressService`. For reporting and cancellation use `$monica-infra-coordination` → `references/task-progress.md`. Keep the exporter and its provider dependencies in `Platform.Infrastructure`. Put the following file in its `Modules/` folder, referencing `Monica.Core` and `Monica.StateStore`. Import the application's exporter namespace as needed. Keep DTOs and annotations in Protocol free of provider dependencies.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;

namespace Platform.Infrastructure.Modules;

public static class ReportExportRegistration
{
    public static ModuleRegistration<ModuleReportExport, ModuleReportExportOption>
        AddReportExport(this IMonicaBuilder builder) =>
        builder.AddModule<ModuleReportExport, ModuleReportExportOption>();
}

public sealed class ModuleReportExport : MonicaModule<ModuleReportExportOption>
{
    public override void Describe(ModuleDescriptor module) =>
        module.Require<ModuleTaskProgress>();

    public override void ConfigureServices(ModuleContext<ModuleReportExportOption> context) =>
        context.Services.AddScoped<ReportExporter>();
}

public sealed class ModuleReportExportOption : ModuleOptions<ModuleReportExport>;
```

Import `Platform.Infrastructure.Modules` in the host. Select the module during composition.

```csharp
builder.AddMonica(monica => monica.AddReportExport());
```

Keep intrinsic dependencies in `Describe` so another module can also request `Require<ModuleReportExport>()`. Register the default services in `ConfigureServices` so either path works. For an explicit provider choice, declare `RequireFeature("report-provider")` in `Describe` and have the selected registration extension register its services and call `SatisfyFeature("report-provider")`. Keep the graph independent of option values.

## Verify the result

Start a test host with the production registration, resolve the exporter from a scope and exercise the output. In the [Module System workbench](../../monica-infra-hosting/references/host-composition.md#module-system-workbench), filter by Custom and inspect the dependency on TaskProgress. The module type determines identity, even when another assembly defines a class with the same name.

Use `$monica-third-party-module-development` when the capability becomes an independently distributed ecosystem package.
