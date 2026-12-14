# Compose by execution semantics

Start with the business outcome. Add a boundary only when it changes who owns state, who may call the operation, what commits, what survives failure, or who manages the work. The following decisions are independent; an approval need not progress through every row.

| Change to the order requirement | Add or reuse | What not to add |
| --- | --- | --- |
| Show an order summary | A [query](../templates/request.md), [handler](../templates/request-handler.md) and materialized [repository](../templates/repository.md) projection | A service that just forwards the read |
| Approve a pending order | A command handler loads the tracked [order](../templates/entity.md) and calls `Approve()` | A job or event to perform the transition |
| Approval also reserves warehouse stock in this domain | A named [domain operation](../templates/domain-service.md) coordinates both objects; each protects its own state | A new public request for each step |
| Deduct local credit or reject the whole approval | Write directly in the same transaction, or queue a before-commit effect if a separate rule owns it | A local EventBus subscriber for the deduction |
| Refresh a disposable in-process cache after success | Publish locally after commit to a [local handler](../templates/event-handler.md#local-handler-example) if a missed refresh is tolerable | A durable job for a rebuildable cache |
| Reliably notify Fulfillment across domains | Stage an [approval fact](../templates/domain-event.md) with `[Outbox]`; use distributed delivery and deduplicate the receive | A shared transaction over HTTP |
| Delay the fulfillment check and let operators rerun it | A [triggered job](../templates/job.md) with its own run identity | Replaying approval or the entire notification |
| Two callers race to approve the same order | Apply one [concurrency contract](aggregate-concurrency.md) to every writer | A role or a queue assumed to serialize replicas |

## Who owns the state?

Find the domain entitled to change the order, then the aggregate that can reject a second approval. The handler loads it and maps the outcome. Introduce a domain service when the rule has to coordinate several objects, even for one caller. A repository supplies tracked state or a completed read; it does not decide whether approval is lawful. If another domain owns credit, negotiate an operation or a fact with that domain rather than reaching into its tables.

## Is it independently callable?

| Intended caller | Shape |
| --- | --- |
| Application code, no public REST route | Published `[ApplicationOperation]` |
| Application code and public HTTP clients | Published `[HttpEndpoint]` |
| HTTP clients only, no generated domain method | Role-local `[HttpEndpoint]` outside the published request namespace |
| Only this operation | A private step on the existing owner; no request or dispatch |

Use the [request template](../templates/request.md) for declarations. **Internal is not Local**: internal describes exposure, Local describes execution in this process. `RunOnRole` requires a placement; an eligible local implementation can satisfy it. It forces neither a network call nor single-instance exclusion. See [invocation](../../../monica-infra-execution/references/invocation.md#contract-and-generation-ownership).

## What must commit together?

If approval without the credit debit is invalid, keep both writes inside the same writable operation and supported transaction. Prefer a direct call when the sequence matters. For a distinct before-commit reaction, enqueue a domain effect through `IDomainEventQueue`; `IDomainEventHandler<T>` runs in the publisher's scope and transaction. Let a failed deduction abort the operation. This repository contract is neither an EventBus `DomainEvent` nor a sixteenth discovered kind. Keep external side effects out.

An active `Shared` transaction cannot cross HTTP. Selecting `Independent` permits a separate commit, changing the business guarantee: the debit may survive a failed approval. If no single transaction can cover both, agree on explicit intermediate states and recovery instead of silently weakening atomicity. A returned failure alone does not request rollback; see [transactions](../../../monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort).

## What must survive failure?

Ordinary `ILocalEventBus.PublishAsync` waits for the `LocalEventHandler` in a fresh DI scope. The handler does not join the publisher's transaction. Exceptions propagate to the awaiting caller and can fail work still in progress, but cannot undo an already committed write. Local publication is not automatically deferred until commit. For a cache that must read committed state, publish only after successful commit or use durable local delivery.

Choose the destination (Local or Distributed) separately from durable handoff (`[Outbox]`). With Outbox, stage the fact with the write; publication acknowledges staging, not handler completion. Delivery after commit can repeat. Use `[Inbox]` for durable receiver deduplication with the receiving writes; external effects still need an idempotency strategy. See [transactional events](../../../monica-infra-persistence/references/transactional-events.md) and `$monica-infra-messaging` → `references/event-bus.md`.

## Who owns execution?

Retry the failed unit, not the whole workflow. Outbox retries delivery of a committed message. EventBus receive policy covers failed consumption. A synchronous caller can retry a safe call within its budget, not blindly repeat a write whose outcome is unknown. A job is appropriate when the *work itself* needs scheduling, distinct attempts, history or operator intervention. A [hosted service](../templates/hosted-service.md) owns continuous consumption; a [seeder](../model/adapters-and-support-types.md#startup-seeder) finishes finite startup preparation.

For a slow external check, keep the wait outside database transactions. A nontransactional orchestrator can commit a short local reservation, call the external system with a stable operation key, then recheck state in a second short write. Define recovery for an interrupted sequence; use a durable handoff when the next step must survive a crash. Moving the whole wait into a transactional event handler does not shorten the transaction. See [operation boundaries](../../../monica-infra-persistence/references/transactions.md).
