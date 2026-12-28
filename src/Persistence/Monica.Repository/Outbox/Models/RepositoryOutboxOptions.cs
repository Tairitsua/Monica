namespace Monica.Repository.Outbox.Models;

/// <summary>Controls durable delivery for one repository context. Event contracts come from EventBus metadata.</summary>
public sealed class RepositoryOutboxOptions
{
    /// <summary>
    /// Uses the context's registered native insert provider for prepared Outbox rows; false keeps EF insertion.
    /// Requires a provider registered on Repository and an active managed transaction on a physical context.
    /// Does not change message identity, capture,
    /// delivery, or audit fields. Native failures never fall back to EF. Both synchronous and asynchronous saves are supported.
    /// </summary>
    public bool UseBulkInsert { get; set; }

    /// <summary>True for a shared store or its writers. Only cross-host transports can deliver their messages.</summary>
    public bool IsShared { get; internal init; }

    /// <summary>Claim duration, five minutes by default. Configure above the transport's normal send timeout.</summary>
    public TimeSpan DeliveryLease { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Maximum messages claimed per delivery pass, including failed attempts; defaults to 100. Does not limit cleanup.</summary>
    public int BatchSize { get; set; } = 100;

    /// <summary>
    /// Maximum simultaneous deliveries per dispatcher across all drain invocations; defaults to one. Timed-out
    /// sends retain capacity until they finish. Claims only free slots. Compatible messages use their
    /// transport's batch capability within this message budget; each batch also obeys that transport's count/byte limits.
    /// Non-batch deliveries keep independent scopes. Only ordered outbox contracts serialize delivery
    /// by stream. A native batch retains all its slots until it finishes.
    /// </summary>
    public int DeliveryConcurrency { get; set; } = 1;

    /// <summary>
    /// Fallback interval between scans, five seconds by default. A local commit wakes an idle worker.
    /// Full batches that made progress continue immediately. Failed scans and wholly unsuccessful
    /// batches wait for this interval even when more messages arrive.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Maximum expired Outbox rows or Inbox receipts deleted by one cleanup statement; defaults to 1,000.</summary>
    public int CleanupBatchSize { get; set; } = 1000;

    /// <summary>Delay before the first cleanup and between cleanup passes; defaults to one minute, independently of delivery.</summary>
    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Maximum elapsed time before starting another cleanup batch; defaults to two seconds.
    /// Each statement commits independently. This budget does not interrupt an in-flight database command;
    /// configure the provider's command timeout to bound individual commands.
    /// </summary>
    public TimeSpan CleanupTimeBudget { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Enables the host-owned delivery worker; disable only when another host drains this store or in deterministic tests.</summary>
    public bool EnableWorker { get; set; } = true;

    /// <summary>Initial delay after a failed send; defaults to one second.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Maximum backoff for a pending message; defaults to five minutes.</summary>
    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Delivered rows older than this are pruned; defaults to seven days. Pending rows are retained.</summary>
    public TimeSpan DeliveredRetention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Optional retention for Inbox receipts in this physical store, measured from ReceivedAtUtc.
    /// Null keeps receipts indefinitely. A positive window requires AddInbox on the store context
    /// and a migration for the receipt time index. Older deliveries can execute again after cleanup.
    /// Cover every producer retry and broker replay window, or leave this unset.
    /// </summary>
    public TimeSpan? InboxRetention { get; set; }

    /// <summary>
    /// Maps the Outbox table for runtime use without owning it in migrations. Set this on contexts that share
    /// a physical database with another context whose migrations create the shared table; leave the default
    /// (owner) on exactly one context per database.
    /// </summary>
    public bool ExcludeFromMigrations { get; set; }

    internal RepositoryOutboxOptions ForWriter(bool useBulkInsert, bool enableWorker)
    {
        var writer = (RepositoryOutboxOptions)MemberwiseClone();
        writer.UseBulkInsert = useBulkInsert;
        writer.EnableWorker = enableWorker;
        writer.ExcludeFromMigrations = true;

        return writer;
    }
}
