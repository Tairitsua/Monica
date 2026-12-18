# UI page state and lifetime ownership

## Choose the owner before extracting state

| What needs to live together? | Owner |
| --- | --- |
| One visit's draft, live polling, parameter changes, focus, interop and dialogs | The component or a session it creates for the visit. The creator retires any owned session. |
| Evidence, portable selection, refresh preferences and transitions shared between routes | A scoped state borrowed from the current interactive server circuit. DI disposes it when the scope ends. |
| A provider scope or DbContext used to read or change data | The backend operation that creates it. Return detached data to the UI. |

For component-owned work use `Monica.UI.Hosting.OperationLifetime` as shown in `$monica-ui-development` → `references/blazor-best-practices.md#22-bound-async-work-to-the-component-lifetime`. The owner cancels pending work and waits for it to finish. For a factory-created visit and a host-owned indexing batch, see `$monica-infra-ai` → `references/knowledge-and-rag.md#page-owned-management-state`.

## Borrow circuit state

Register a state such as `context.Services.AddScoped<RepositoryDashboardState>()` in `ConfigureServices` when sibling routes should share it. A circuit does not cover every browser tab or a new document. A departing component releases its own subscriptions and pending work. Leave injected state available for the next route.

Use a separate gate in the shared state when reads and commands must run in order. Hold it until the actual operation completes, including any related refresh. A component can cancel its own request while waiting. The gate coordinates callers of this instance only.

Capture the exact target before confirmation, pass the caller token through the operation and recheck authority and request identity before acting. Preserve an unavailable selection instead of silently substituting another record. Check both the Facade result and any per-provider failure or unsupported status in its data. Keep read failures distinct from empty results. Preserve the command outcome if its follow-up read fails. See [Repository diagnostics](refactoring-examples.md#repository-diagnostics).

## Coordinate notifications and polling deliberately

Notify subscribers when another owner changes shared data independently. An awaited UI event already gives Blazor an opportunity to render. For external notifications, track the `InvokeAsync` task and recheck the visit inside the callback. Unsubscribing leaves already-dispatched callbacks in flight.

Share the polling interval if needed. Keep the live loop and its callback with the visit, and drain the old loop before replacing it. See `$monica-ui-development` → `references/auto-refresh-page-pattern.md`.
