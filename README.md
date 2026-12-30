# Monica

**A .NET application framework for teams working with coding agents.**

[![Build](https://github.com/Tairitsua/Monica/actions/workflows/unit-tests.yml/badge.svg)](https://github.com/Tairitsua/Monica/actions/workflows/unit-tests.yml) [![NuGet](https://img.shields.io/nuget/vpre/Monica.Core.svg?color=5146df)](https://www.nuget.org/packages/Monica.Core) [![MIT](https://img.shields.io/github/license/Tairitsua/Monica)](LICENSE.txt)

[Get started](https://monica.dpdns.org/docs/getting-started) · [Try the workbench](https://monica.dpdns.org/workbench) · [Agent Skills](https://monica.dpdns.org/skills) · [简体中文](README.zh_CN.md)

Give your agent a feature request. Monica’s Skills and C# templates show it where the code belongs. Tests and live workbenches give your reviewer a way to check the result.

> **.NET 10 · 1.0.0-rc.16** · Release candidate. Public contracts can still change before 1.0.

## Try one change

You can use either path without installing Monica Guide or any local Skills.

### Add a recurring job to an ASP.NET Core project

[Copy the task brief](https://monica.dpdns.org/docs/getting-started/recurring-job) into your coding agent or follow the same guide by hand.

> Log a timestamp every 30 seconds in Development. Use an isolated, in-memory scheduler. Keep my home page and routes intact. Show me two successful runs in the workbench.

Use `Monica.JobScheduler.UI` at the same version as the rest of your Monica packages. Extend the host’s existing `AddMonica` callback. If the executable has no `.razor` files, set `<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>` in its project file so the workbench can load Blazor.

Open `/jobs/executions`. Refresh and match two **Minimal heartbeat** entries to the log, about 30 seconds apart. Restarting clears the in-memory history.

[Job template](skills/monica-application-building-blocks/references/templates/job.md) · [Scheduler Skill](skills/monica-infra-jobs/references/scheduler.md) · [Standalone example](examples/JobSchedulerMinimal/Program.cs)

### Build a small HTTP API

With .NET 10, install the [order API template](src/Tooling/Monica.Templates) from this checkout.

```bash
dotnet new install ./src/Tooling/Monica.Templates/templates/monica-orders
cd ..
dotnet new monica-orders --name Acme.Orders
cd Acme.Orders
dotnet run --project Acme.Orders.Api -- --urls http://127.0.0.1:5276
```

Use the generated README to try `POST /orders` and `GET /orders/{id}`. Three projects separate domain state, HTTP actions and hosting. Orders live in memory. The role owns its DTOs until another caller needs a shared contract.

### Explore the full reference application

From the root of this repository with the .NET 10 SDK, run the [order example](examples/Monica.ReferenceApplication).

```bash
dotnet run --project examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api --launch-profile Manual
```

Open [Orders](http://localhost:5275/orders) and approve `MON-1002`. In a fresh instance, the draft count drops from **2 to 1**. Refresh to check the approval. Restarting resets the sample data.

[Follow the order](https://monica.dpdns.org/docs/getting-started/orders) · [Create a new .NET host](src/Tooling/Monica.Templates) · [Explore in the browser](https://monica.dpdns.org/workbench)

## What happens when reporting moves to another process?

The [ordering query API](examples/Monica.ReferenceApplication/src/Shared/Platform.Protocol/Domains/Ordering/IOrderingQueryApi.cs) requires an active owner to count draft orders.

```csharp
[ApplicationContract(ReferenceDomains.Ordering, OperationIntent.Query)]
public interface IOrderingQueryApi
{
    [Operation(Placement = OperationPlacement.ActiveOwner)]
    Task<Result<OrderBacklogDto>> GetOrderBacklogAsync(CancellationToken cancellationToken = default);
}
```

The [caller](examples/Monica.ReferenceApplication/src/Domains/Ordering/Roles.Ordering/DomainServices/DomainServiceOrderBacklog.cs) injects `IOrderingQueryApi` in both deployments. The [reporting handler](examples/Monica.ReferenceApplication/src/Domains/Ordering/Roles.Ordering.Reporting/Queries/QueryHandlerGetOrderBacklog.cs) requires `Ordering.ReadBacklog`. It omits `[PublicHttp]`, so local and authenticated internal calls can reach it while it stays out of public API descriptions.

With the host’s roles, receivers, transport and caller trust configured, the [behavior tests](tests/Test.Monica.Reference.Api/Composition/InternalOperationTests.cs) exercise three paths.

| Placement | What you can verify |
| --- | --- |
| Reporting is local | The operation runs in process. Zero outbound calls. |
| Reporting is remote | One call reaches Reporting. Admission and business authorization both apply. |
| A shared physical transaction is active | A required remote call fails before sending. Zero outbound calls. |

Run the tests in another terminal from the repository root.

```bash
dotnet test tests/Test.Monica.Reference.Api --filter FullyQualifiedName~InternalOperationTests
```

The transport is a host decision. Monica currently ships HTTP for remote calls. gRPC is reserved for a future adapter. A remote operation with an independent commit cannot be rolled back by the caller’s transaction.

[Explore placement](https://monica.dpdns.org/docs/guides/split-reporting) · [Transaction boundaries](https://monica.dpdns.org/blog/transaction-boundaries) · [Design notes on Service Weaver](https://monica.dpdns.org/blog/service-weaver)

## Inspect the running system

[![Watch the 54-second Monica workbench tour](https://raw.githubusercontent.com/Tairitsua/Monica/dda9bd982a0aa48e862eb37b39abc1316d6cb39a/.github/media/tour-poster.webp)](https://monica.dpdns.org/demo/media/tour.html?film=readme&lang=en)

Explore a running Monica app. Follow a [module dependency](https://monica.dpdns.org/demo?view=/modules/dependencies&lang=en), find a [request handler](https://monica.dpdns.org/demo?view=/building-blocks/catalog&lang=en), or inspect [job executions](https://monica.dpdns.org/demo?view=/jobs/executions&lang=en).

The public workbenches are read-only. You can [create and approve an order](https://monica.dpdns.org/demo?view=/showcase/orders&lang=en) in your own session. Scheduled checks use shared sample orders. In your own host, grant access to each workbench before exposing it.

## Keep the team’s conventions in the project

- Write down the project’s domain boundaries, roles and conventions. The [application Skill](skills/monica-application/SKILL.md) tells agents what to read first.
- Choose a [building block template](https://monica.dpdns.org/templates). Compare it with a nearby implementation and verify the change with [behavior tests](skills/monica-application-unit-testing/SKILL.md).
- Read the [Skills](skills/) directly. For offline work or a shared project installation, [set up Monica Guide](https://monica.dpdns.org/docs/getting-started/agent-setup).

## Packages and community

[Stable packages](https://monica.dpdns.org/modules) form the supported 1.0 path. Integrations are optional adapters. Labs can change quickly. For independent packages, see [extension development](skills/monica-third-party-module-development/SKILL.md) and [branding](BRANDING.md).

[Documentation](https://monica.dpdns.org/) · [Read-only API](https://api.monica.dpdns.org/) · [Changelog](CHANGELOG.md) · [Contributing](CONTRIBUTING.md) · [Issues](https://github.com/Tairitsua/Monica/issues) · [Discussions](https://github.com/Tairitsua/Monica/discussions) · [Security](SECURITY.md)

Monica is [MIT licensed](LICENSE.txt). The [additional permission for template output](TEMPLATE-OUTPUT-LICENSE.md) lets you ship covered template and generated code in commercial or closed-source applications without including Monica's license notices for that code. See [third-party notices](THIRD-PARTY-NOTICES.md) for project acknowledgments and component information.
