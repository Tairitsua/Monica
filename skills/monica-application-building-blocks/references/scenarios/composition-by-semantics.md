# Compose by execution semantics

Start with one business outcome. Identify the state owner, which writes must succeed together, and what a caller can rely on after a crash. Check the project spec and actual host, routing and store configuration. Prefer the simplest composition that preserves those guarantees.

## Choose the smallest design

| Change to the order workflow | Composition |
| --- | --- |
| Show an order summary | A [query](../templates/operation.md) returning a materialized [repository](../templates/repository.md) projection. |
| Approve a draft | A command loads the tracked [order](../templates/entity.md) and calls `Approve()`. The order can reject a second approval. |
| Also reserve stock owned by this domain | A [domain service](../templates/domain-service.md) coordinates objects. Each protects its own invariants. One caller is enough. |
| Deduct credit in another domain in the same commit | Call the generated `ICreditCommandApi` in the same writable UnitOfWork when the call can run locally and the stores can enlist together. |
| Credit executes locally but uses another connection | Local delivery remains possible. Shared physical commit does not. Revisit store selection or agree on separate outcomes and recovery. |
| Credit requires remote execution | An active physical transaction cannot cross HTTP. If joint success is mandatory, change placement or revisit the promise before splitting commits. |
| Notify Fulfillment reliably after approval | Stage an [approval event](../templates/domain-event.md) with `[Outbox]`. Protect the receiver from duplicates. |
| Refresh a rebuildable local cache | Publish to a [local handler](../templates/event-handler.md#local-handler-example) after commit if missing a refresh is acceptable. |
| Return a durable receipt before slow processing | Persist acceptance first. Process pending work in another short transaction. Define recovery after interruption. |
| Schedule a check or allow operators to rerun it | Use a [job](../templates/job.md) with its own execution identity. |
| Several entry points can approve the same order | Protect all writers with the same [database concurrency contract](aggregate-concurrency.md). |

## Is it independently callable?

Keep private steps with the method, entity, repository or domain service that owns them. Use a [typed contract](../templates/application-contract.md) when application code needs to call a method, even within one role. Use an [HTTP-only action](../templates/operation.md) for public clients alone.

Check [invocation](../../../monica-infra-execution/references/invocation.md) before introducing a network boundary. Ordinary calls can use packaged passive implementations. `ActiveOwner` requires the owning role to be active and still permits local execution. Authority policy can select a remote destination.

## What must commit together?

Prefer a direct generated call when sequence matters. `ApiTransaction.Shared` participates in an enclosing transaction. Sequential top-level calls commit separately. Verify [connection, provider and isolation requirements](../../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls). For a distinct same-domain reaction before commit, enqueue an effect through `IDomainEventQueue`. Keep external effects out of that transaction.

Keep retries with the transaction owner. Reject invalid changes before staging writes. When moving a child into the parent's transaction, check whether partial writes previously rolled back independently. A failed result permits commit and there is no nested savepoint. [Abort explicitly](../../../monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort) when the parent must roll back. Use an independent commit only when its effects may survive failure of the caller.

## What must survive failure?

Ordinary local publication waits for a separate scope. It can run before the writer commits. Choose Local or Distributed for the destination, then decide whether the handoff must survive a crash. Use [transactional events](../../../monica-infra-persistence/references/transactional-events.md) for durable staging and receiver deduplication. For subscription and retry behavior see `$monica-infra-messaging` → `references/event-bus.md`.

Persist states that change the next legal action or identify work that must resume. A queue in memory requires an explicit decision about loss and backpressure. For external effects use stable operation IDs, recheck state after long waits and reconcile uncertain outcomes before retrying.

## Who owns execution?

Retry the failed unit. Outbox retries delivery, a subscriber retries consumption and a job owns an independent run. Use a [hosted service](../templates/hosted-service.md) for a continuous consumer and a [seeder](../model/adapters-and-support-types.md#startup-seeder) for finite startup preparation.

Before adding a queue, lock or compensation step, identify the failure it prevents. Before removing one, check how the design still protects ingress, isolation, deduplication and recovery where applicable.
