# Compose by execution semantics

Start from the simplest composition that satisfies the business promise. Every added boundary must justify what breaks if it is removed; existing code is evidence of constraints, not an immutable constraint itself, and every removed boundary must explain how its previous guarantees are preserved.

## Decide in order

Work through these six steps before adding mechanisms or copying an existing split:

1. **Business promise:** identify which outcomes must succeed or fail together and which may finish later.
2. **Failure semantics:** at each critical interruption point, decide which facts must survive (for example, an accepted receipt) and which must roll back.
3. **Runtime facts:** check the repository's `<project>-application-spec` and actual code for local host inclusion, authority routing policies, `[RunOnRole]` requirements, shared scoped database connections and transaction isolation requirements. Never infer HTTP or separate commits from a different Domain, Role or AppId alone.
4. **Minimal from-scratch design:** test whether direct generated API calls (`I{Domain}CommandApi` / `I{Domain}QueryApi`) and the fewest commits can satisfy the promise.
5. **Reassess existing boundaries:** distinguish real physical or business constraints (remote runtime, external I/O, wire backpressure, partial-write rollback semantics) from accidental legacy splits (such as a child handler opening its own DI scope or an inherited memory queue).
6. **Add only proven boundaries:** introduce an independent commit, queue, event, job, lock or extra state only when the minimal design demonstrably fails a concrete constraint.

## Single-variable contrast cases

Notice how changing one condition—not the domain boundary alone—changes the right composition:

| Business requirement | Add or reuse | What not to add |
| --- | --- | --- |
| Show an order summary | A [query](../templates/request.md), [handler](../templates/request-handler.md) and materialized [repository](../templates/repository.md) projection | A service that just forwards the read |
| Approve a pending order | A command handler loads the tracked [order](../templates/entity.md) and calls `Approve()` | A job or event to perform the transition |
| Approval also reserves stock in this domain | A named [domain operation](../templates/domain-service.md) coordinates both objects; each protects its own state | A new public request for each step |
| Approval must also deduct credit in another domain; both run locally on one shared scoped connection | Call the peer domain's generated `ICreditCommandApi` with default `ApiTransaction.Shared` inside one writable UnitOfWork | A distributed event, independent commit, verification query or compensation state machine |
| Same joint credit requirement, but credit is forced remote by authority policy, omitted host or separate database | Negotiate a weaker atomic promise or explicit reservation, idempotent identity and recovery | A `Shared` transaction across HTTP (fails fast) |
| Approval succeeded and Fulfillment must eventually be notified across domains | Stage an [approval fact](../templates/domain-event.md) with `[Outbox]`; deliver asynchronously and deduplicate receive with `[Inbox]` | Holding the approval transaction open for downstream delivery |
| Refresh a disposable in-process cache after success | Publish locally after commit to a [local handler](../templates/event-handler.md#local-handler-example) if a missed refresh is tolerable | A durable job for a rebuildable cache |
| Caller needs a fast durable receipt while downstream cross-domain work is slower or ingress frames wait serially | Tx 1 persists durable `Pending` work; one bounded-concurrency [hosted service](../templates/hosted-service.md) runs Tx 2 in a `Shared` transaction | An in-memory queue as the source of truth plus a separate recovery job |
| Delay a follow-up check and let operators rerun or inspect attempts | A [triggered job](../templates/job.md) with its own run identity | Replaying approval or the entire notification |
| Two callers or replicas race to update the same aggregate in one database | Apply one database [concurrency contract](aggregate-concurrency.md) (unique constraint, version token, conditional update or row lock) | A Redis distributed lock disconnected from the DB transaction, or assuming one role/queue serializes replicas |

## Apply the deletion test

Before introducing any extra boundary, answer one concrete question: **if this mechanism is removed, which exact scenario violates which business promise or runtime constraint?** Generic answers such as "better decoupling", "higher reliability" or "future scalability" do not qualify.

| Proposed mechanism | Must prove what fails without it |
| --- | --- |
| `ApiTransaction.Independent` or separate write scope | Which writes must remain committed even when surrounding writes fail? |
| Remote call or `[RunOnRole]` | Which required capability, live connection/resource or authority cannot execute locally? |
| `[Outbox]` | Which committed fact must survive a process crash before delivery? |
| `[Inbox]` | Which duplicate delivery would cause an unacceptable duplicate business effect? |
| In-memory queue (`Channel<T>`) | Why direct execution is unsuitable, and how restart loss and backpressure are handled? |
| `RecurringJob` / `TriggeredJob` | Why work needs independent scheduling, run history or operator control? |
| Distributed lock (`$monica-infra-coordination`) | Why database constraints, conditional updates or transactional locks cannot protect the resource? |
| Persisted intermediate state or compensation | Which irreducible commit gap or external uncertainty requires an observable durable state? |

Apply the same test in reverse when **removing** an existing boundary: identify every guarantee the old split actually provided (such as partial-write rollback, ingress isolation, isolation level or deduplication) and confirm how the simpler design preserves it.

## Who owns the state?

Find the domain entitled to change the order, then the aggregate that can reject a second approval. The handler loads it and maps the outcome. Introduce a domain service when the rule has to coordinate several objects, even for one caller. A repository supplies tracked state or a completed read; it does not decide whether approval is lawful. If another domain owns credit, call its published API or exchange a fact rather than reaching into its tables.

## Is it independently callable?

| Intended caller | Shape |
| --- | --- |
| Application code, no public REST route | Published `[ApplicationOperation]` |
| Application code and public HTTP clients | Published `[HttpEndpoint]` |
| HTTP clients only, no generated domain method | Role-local `[HttpEndpoint]` outside the published request namespace |
| Only this operation | A private step on the existing owner; no request or dispatch |

Use the [request template](../templates/request.md) for declarations. **Internal is not Local**: internal describes exposure, Local describes execution in this process. `RunOnRole` requires a placement; an eligible local implementation can satisfy it. It forces neither a network call nor single-instance exclusion. See [invocation](../../../monica-infra-execution/references/invocation.md#contract-and-generation-ownership).

## What must commit together?

Keep writes that must commit together inside one writable operation and supported transaction. Prefer a direct generated API call with default `ApiTransaction.Shared` when sequence matters and local execution, a common writable UnitOfWork owner, compatible shared `DbConnection` and matching isolation level all hold. Without an enclosing UnitOfWork, sequential `Shared` calls still commit separately; child operations cannot upgrade an already-started isolation level.

Keep **business responsibility separate from transaction ownership**: reusable child command handlers express business outcomes and join the caller's UnitOfWork by default instead of opening their own independent DI scope for writes. Keep outer conflict retries on the transaction owner. For a distinct before-commit reaction inside the same domain, enqueue an effect through `IDomainEventQueue`; `IDomainEventHandler<T>` runs in the publisher's scope and transaction. Keep external side effects out.

When merging a previously independent child operation into a `Shared` transaction, recheck its **partial-write rollback** semantics. Monica does not create nested savepoints, and a returned failed `Result` commits by default. Reject invalid requests before staging writes whenever possible; if a business rejection occurs after partial writes, explicitly abort via `IUnitOfWorkManager.Current.Abort(...)` or let an exception roll back the whole transaction, then record rejection or retry metadata in a short separate update if needed.

An active `Shared` transaction cannot cross HTTP. Selecting `Independent` permits a separate commit and weakens atomicity: the child write may survive a failed caller. Merging local writes removes unnecessary split-commit verification, but does not eliminate inherent idempotency needs (duplicate delivery, concurrent manual vs automatic runs, ambiguous database disconnects during commit, or post-commit external sends). See [transactions](../../../monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort).

## What must survive failure?

Ordinary `ILocalEventBus.PublishAsync` waits for the `LocalEventHandler` in a fresh DI scope. The handler does not join the publisher's transaction. Exceptions propagate to the awaiting caller and can fail work still in progress, but cannot undo an already committed write. Local publication is not automatically deferred until commit. For a cache that must read committed state, publish only after successful commit or use durable local delivery.

Choose the destination (Local or Distributed) separately from durable handoff (`[Outbox]`). With Outbox, stage the fact with the write; publication acknowledges staging, not handler completion. Delivery after commit can repeat. Use `[Inbox]` for durable receiver deduplication with the receiving writes; external effects still need an idempotency strategy. See [transactional events](../../../monica-infra-persistence/references/transactional-events.md) and `$monica-infra-messaging` → `references/event-bus.md`.

For persisted state machines, ask whether each state represents an **observable durable business fact** that governs legal next actions or requires distinct handling. Avoid persisting transient code-progress states (such as `Processing`, `Verifying` or `PendingWriteback`) when a short transaction and database row lock can replace them; simplify the state machine without discarding business outcomes, failure reasons or retry metadata.

## Who owns execution?

Retry the failed unit, not the whole workflow. Outbox retries delivery of a committed message. EventBus receive policy covers failed consumption. A synchronous caller can retry a safe call or confirmed rollback from a fresh scope within its budget, never blindly replaying an ambiguous commit or irreversible external side effect. A job is appropriate when the *work itself* needs scheduling, distinct attempts, history or operator intervention. A [hosted service](../templates/hosted-service.md) owns continuous consumption or bounded draining of durable pending work; a [seeder](../model/adapters-and-support-types.md#startup-seeder) finishes finite startup preparation.

For a slow external check or serial wire/channel ingress, keep the wait outside database write transactions. Commit a short durable acceptance (`Pending`) first, then process in a separate short transaction or call the external system with a stable operation key and recheck state in a second write. Define recovery for interrupted sequences; moving a slow wait into a transactional event handler does not shorten the transaction. See [operation boundaries](../../../monica-infra-persistence/references/transactions.md).
