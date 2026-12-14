# Aggregate concurrency

`ApplicationRequestHandler` coordinates the operation, the entity or domain service owns the invariant, and the repository and unit of work enforce the chosen persistence boundary.

## Protected boundary

Identify the business key, all write entry points, authoritative state, and side effects. Choose conflict detection or mutual exclusion and define whether callers need synchronous results. A process-local keyed lock protects one process. `RunOnRole` selects placement, not a singleton replica or per-key mailbox. Serializable transactions can reject conflicts; they promise neither FIFO admission nor automatic retry.

All relevant writers must obey the same consistency contract, including API calls, events, jobs, synchronization, and administration. Independent databases and external caches do not join a transaction merely through co-location.

## Compose existing building blocks

- Publish normal Command/Query requests and generated domain clients. Identify the aggregate by its business key.
- Entities or meaningful DomainServices own invariants. Repositories own database-specific concurrency access.
- Use the [transaction contract](../../../monica-infra-persistence/references/transactions.md) for scopes, participants, commit, and rollback.
- Select concurrency tokens, conditional updates, or provider-appropriate transactional locking for the invariant. Test production-provider semantics with that provider; SQLite cannot prove another database's isolation.
- When exclusion must cover nontransactional state, define shared coordination, timeout, loss, ownership, and release. A lease without loss handling or fencing is not an unlimited exclusivity guarantee.
- Use an Outbox for reliable notifications where adopted. Preserve after-commit behavior: SQL commit and external delivery are separate outcomes.

Retry only identified transient conflicts from fresh scopes and fresh state. Never blindly replay validation failures, ambiguous commits, or irreversible external effects. Bound retries and surface explicit conflict/retryable outcomes. Acquire multiple keys in stable order; nested calls must not reacquire a non-reentrant lock they already own.

## Verify concurrency

Exercise all writers against the same key and verify that independent keys can progress. Check persisted outcomes on rollback, conflict, cancellation, and repeated delivery. Verify that scopes and locks are released and that external delivery follows the documented commit boundary.
