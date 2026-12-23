namespace Monica.JobScheduler.Models.Execution;

/// <summary>Scope-wide queue counts, independent of the loaded jobs and execution samples.</summary>
/// <param name="Queued">All waiting executions, including delayed work and retries.</param>
/// <param name="Running">All running executions, including expired leases awaiting recovery.</param>
public readonly record struct JobQueueCounts(int Queued, int Running);
