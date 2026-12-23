namespace Monica.JobScheduler.Models.Execution;

/// <summary>A bounded snapshot of due occurrences plus the time until the first future occurrence, measured by the store.</summary>
public sealed record JobScheduleWindow(IReadOnlyList<RecurringScheduleCursor> Due, TimeSpan? NextDelay);
