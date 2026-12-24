# Compose by execution semantics

Start with one business outcome. Identify the state owner, which writes must succeed together, and what a caller can rely on after a crash. Check the project spec and actual host, routing and store configuration. Prefer the simplest composition that preserves those guarantees.

## Choose the smallest design

| Change to the order workflow | Composition |
| --- | --- |
| Show an order summary | A [query](../templates/operation.md) returning a materialized [repository](../templates/repository.md) projection. |
| Approve a draft | A command loads the tracked [order](../templates/entity.md) and calls `Approve()`. The order can reject a second approval. |
| Deduct credit in another domain in the same commit | [Check placement and stores](#what-must-commit-together) before calling `ICreditCommandApi`. |
| Credit requires remote execution | An active physical transaction cannot cross HTTP. If joint success is mandatory, change placement or revisit the promise before splitting commits. |
| Notify Fulfillment reliably after approval | Stage an [approval event](../templates/domain-event.md) with `[Outbox]`. Protect the receiver from duplicates. |
| Refresh a rebuildable local cache | Publish to a [handler on an in-process bus](../templates/event-handler.md#handler-example) after commit if missing a refresh is acceptable. |
| Return a durable receipt before slow processing | Persist acceptance first. Process pending work in another short transaction. Define recovery after interruption. |
| Schedule a check or allow operators to rerun it | Use a [job](../templates/job.md) with its own execution identity. |
| Several entry points can approve the same order | Protect all writers with the same [database concurrency contract](aggregate-concurrency.md). |

## Is it independently callable?

Keep private steps with the method, entity, repository or domain service that owns them. Use a [typed contract](../templates/application-contract.md) when application code needs to call a method, even within one role. Use an [HTTP-only action](../templates/operation.md) for public clients alone.

An API can execute locally on a passive role. Check [placement and authority](../../../monica-infra-execution/references/invocation.md#application-hosts-placement-and-authority) before introducing a network boundary.

## What must commit together?

To approve an order and deduct credit atomically, let the approval command call `ICreditCommandApi` before returning.

1. Check [delivery](../../../monica-infra-execution/references/invocation.md#application-hosts-placement-and-authority). If credit must run remotely, change placement or agree on separate outcomes and recovery before splitting commits.
2. Check [transaction participation](../../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls). Even local execution cannot share a physical commit across separate connections.
3. Reject invalid changes before writing. To undo earlier writes, let a `BusinessException` escape the owner. When a failed child result must prevent commit even if caught, use `result.EnsureSuccess(manager)` to [abort the transaction](../../../monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort). Retry at the owner. Verify committed rows with `$monica-application-unit-testing` → `references/templates.md#shared-local-calls`.

For a separate same-domain reaction before commit, use `IDomainEventQueue`. Keep external effects outside the transaction.

## What must survive failure?

Ordinary local publication waits for a separate scope. It can run before the writer commits. Choose Local or Distributed for the destination, then decide whether the handoff must survive a crash. Use [transactional events](../../../monica-infra-persistence/references/transactional-events.md) for durable staging and receiver deduplication. For subscription and retry behavior see `$monica-infra-messaging` → `references/event-bus.md`.

Persist states that change the next legal action or identify work that must resume. A queue in memory requires an explicit decision about loss and backpressure. For external effects use stable operation IDs, recheck state after long waits and reconcile uncertain outcomes before retrying.

## Who owns execution?

Retry the failed unit. Outbox retries delivery, a subscriber retries consumption and a job owns an independent run. Use a [hosted service](../templates/hosted-service.md) for a continuous consumer and a [seeder](../model/adapters-and-support-types.md#startup-seeder) for finite startup preparation.

For an observable export, let the execution owner publish progress and authorize cancellation. Adding progress alone requires no queue. See `$monica-infra-coordination` → `references/task-progress.md`.
