# Split workbench responsibilities

## Repository diagnostics

When a component mixes database access, permission decisions, shared selection and rendering, follow the path of a single operation. For example, a user selects a context, approves a migration and then refreshes its status. Each step below has a different owner under `src/Persistence/`.

| Responsibility | Example |
| --- | --- |
| Capture the exact context ID, confirm with the user and cancel a pending dialog on exit | `Monica.Repository.UI/UIRepository/Components/RepositoryWorkbench.razor.cs` |
| Serialize transitions across routes and preserve the migration outcome if refreshing fails | `Monica.Repository.UI/UIRepository/State/RepositoryDashboardState.cs` |
| Check `RepositoryPermissions.Migrate` for the command and expose a result to the UI | `Monica.Repository/Facades/RepositoryDiagnosticsFacade.cs` |
| Open a fresh scope, resolve the selected DbContext and perform the provider work | `Monica.Repository/Persistence/Services/RepositoryDbContextDiagnosticsService.cs` |

The [runtime module](module-layout.md) owns authorization and data access. Keep infrastructure services independent of Facades. Extract replaceable provider behavior behind an abstraction when implementations vary. The [UI state](page-state-pattern.md#borrow-circuit-state) borrows the Facade and shares detached outcomes. For host registration and permissions see `$monica-infra-persistence` → `references/repository-diagnostics.md`.

## Scheduler readiness

A refresh can finish after the user leaves or after another snapshot arrives. In `src/Jobs/Monica.JobScheduler.UI/Components/SchedulerWorkspace.razor`, `OperationLifetime` tracks active requests through component retirement. A separate readiness version rejects superseded results while the component is still alive.

For a page that creates its own state and inspectors, see `src/Jobs/Monica.JobScheduler.UI/Pages/SchedulerStatisticsPage.razor`. The page releases its subscriptions and coordinates retirement of each owner. A dialog decision can unblock a pending operation, so initiate dialog cancellation before waiting on that operation.
