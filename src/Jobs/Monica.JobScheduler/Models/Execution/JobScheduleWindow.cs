namespace Monica.JobScheduler.Models.Execution;

/// <summary>One ordered, bounded poll of a host's owners, measured entirely on the store clock.</summary>
/// <param name="Due">Ready-to-submit requests. Only the locked materialization reads the execution policy.</param>
/// <param name="ObservedAtUtc">The store time used for this window. Unused for an empty catalog.</param>
/// <param name="NextCheckUtc">
/// Earliest future occurrence, the observation time for a full batch, or null when no further check is known.
/// The caller also considers the next occurrences returned by materialization.
/// </param>
public sealed record JobScheduleWindow(
    IReadOnlyList<RecurringOccurrenceMaterialization> Due, DateTimeOffset ObservedAtUtc, DateTimeOffset? NextCheckUtc);
