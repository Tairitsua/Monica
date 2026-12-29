# Diagnose persistence operations

Start with the failing boundary and inspect its owning contract.

## Symptom routing

| Symptom | Check |
| --- | --- |
| Repository write is missing, has no owner or survives rollback | Check the [domain selection](transactions.md#domain-defaults-and-shared-connections) and use the command's scoped context. Verify success and an escaping exception with fresh reads. |
| Missing request keys collide in a unique index | Compare the stored value with SQL `NULL`, inspect [column defaults](repositories.md#apply-entity-conventions) and check the provider's unique-index rules. |
| Operation rolls back unexpectedly | Escaping exception, explicit abort, failed-context flush, or provider commit failure in [transactions](transactions.md). |
| Business failure returned, but writes committed | Normal completion commits staged/flushed writes. Inspect child results and call `Abort(...)` explicitly; see [business outcomes](transactions.md#business-outcomes-and-explicit-abort). |
| Saves stall while `Executed DbCommand` timings stay short | Enable `Microsoft.EntityFrameworkCore.Database.Transaction` at Debug and correlate transaction/savepoint commands with provider waits; see [save ownership](transactions.md#save-ownership-and-database-commands). |
| Later Outbox/save/commit rejects after a caught abort | Inspect `TransactionRollbackOnlyException.FirstFailure`, its `InnerException`, and transaction/trace IDs; see [first-failure diagnostics](transactions.md#first-failure-diagnostics). |
| `DbContext` is not a participant in the active transaction | Compare domain mapping, DI scope, shared `DbConnection` instance, and any physical sharding adapter (matching connection strings alone do not share a transaction). |
| Shared call rejects a remote or independent store | Check role/authority routing and active transaction state; co-locate compatible participants or explicitly select `ApiTransaction.Independent`. |
| Later call reports the operation scope has ended | Check for direct manager reuse or retained scoped services; completed managers are single-use. See [Shared and independent API calls](transactions.md#shared-and-independent-api-calls). |
| Event is not delivered or is delivered repeatedly | Primary-context Outbox/Inbox registration, migrations, and staging in [transactional events](transactional-events.md); then [trace one Outbox message](#trace-one-outbox-message). |
| Outbox cleanup is slow or the table keeps growing | Retention window, cleanup batch/budget, timestamp index, and provider execution plan in [Outbox delivery and maintenance](transactional-events.md#outbox-delivery-and-maintenance). |
| PostgreSQL/GaussDB rejects a UTC timestamp parameter | Outbox/Inbox UTC mapping in [transactional events](transactional-events.md). |
| Activity table shows another database or pool counts differ | Server-visible rows vs selected-database summaries in [Repository diagnostics](repository-diagnostics.md#read-provider-activity). |
| Migration history counts differ or bulk update partially fails | Assembly/history scope and sequential command outcomes in [Repository diagnostics](repository-diagnostics.md#inspect-and-apply-migrations). |

## Trace one Outbox message

Start with the physical store selected by the staging context. Check its [local progress and metrics](transactional-events.md#outbox-delivery-and-maintenance) on each dispatching replica. Use the deployed EF table and column mappings. This read-only PostgreSQL example binds `$1` to the message ID and omits the body and exception text.

```sql
SELECT m."Sequence", m."ServiceKey", m."TopicName", m."CreatedAtUtc",
       m."DeliveredAtUtc", m."Attempts", m."LeaseUntilUtc", m."NextAttemptAtUtc",
       m."LastError" IS NOT NULL AS has_error, m."OutboxPosition",
       (SELECT p."Sequence" FROM "MonicaOutbox" AS p
        WHERE p."DeliveredAtUtc" IS NULL AND p."TransportKey" = m."TransportKey"
          AND (p."OutboxPosition", p."Sequence") < (m."OutboxPosition", m."Sequence")
        ORDER BY p."OutboxPosition", p."Sequence" LIMIT 1) AS blocking_sequence
FROM "MonicaOutbox" AS m
WHERE m."MessageId" = $1;
```

- Missing rows can reflect a different store, a rollback or cleanup after delivery. A delivery timestamp confirms transport acceptance and the database update. Verify downstream processing separately.
- For pending rows, check the ordered predecessor across all routes, then compare lease expiry and retry time with UTC. A predecessor in backoff or under lease still blocks its stream.
- `Attempts` counts claims. Zero means no claim yet. Check the worker, the exact service key (empty for the default), available slots and the progress of earlier claims. A positive count can include an interruption before send. An uncertain acknowledgment can lead to replay. Keep deduplication in place and never clear leases to force a retry.

## Provider and retry diagnostics

- **GaussDB `acquire lwlock / UniqueSqlEvictLock`:** indicates Unique SQL statistics eviction contention rather than a business row lock; verify the deployed build's Unique SQL capacity and statement fingerprinting behavior (current managed saves omit per-save GUID savepoints).
- **Repeatedly failing event handlers:** reproduce with the real handler policy and primary Inbox context. Never remove participant guards, flip every child call to `Independent`, or misclassify an unexplained database fault as a permanent business failure just to stop retries.
