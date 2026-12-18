using Monica.JobScheduler.Models.Definitions;

namespace Monica.JobScheduler.Models.Execution;

/// <summary>
/// Captures the admission facts shared by the execution stores. A replay compares the original request
/// before looking up today's definition. Scheduled occurrences also bind the cursor's captured policy.
/// </summary>
internal readonly record struct JobExecutionAdmission
{
    private JobExecutionAdmission(
        JobEnqueueRequest request,
        JobExecutionOrigin origin,
        JobExecutionTemplate? scheduledTemplate = null,
        JobExecutionSkipReason? skipReason = null)
    {
        Request = request;
        Origin = origin;
        ScheduledTemplate = scheduledTemplate;
        SkipReason = skipReason;
    }

    internal JobEnqueueRequest Request { get; }
    internal JobExecutionOrigin Origin { get; }
    internal JobExecutionTemplate? ScheduledTemplate { get; }
    internal JobExecutionSkipReason? SkipReason { get; }
    internal DateTimeOffset? RecurringOccurrenceUtc => ScheduledTemplate is null ? null : Request.AvailableAtUtc;
    internal JobExecutionState InitialState => SkipReason is null ? JobExecutionState.Queued : JobExecutionState.Skipped;

    internal static JobExecutionAdmission Triggered(JobEnqueueRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        return new(request, JobExecutionOrigin.Triggered);
    }

    internal static JobExecutionAdmission RunNow(JobRecurringRunNowCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.Validate();
        return new(new JobEnqueueRequest
        {
            InstanceId = command.InstanceId,
            SchedulerScopeKey = command.SchedulerScopeKey,
            OwnerKey = command.OwnerKey,
            JobKey = command.JobKey,
            EnqueueReason = "Operator requested an immediate recurring execution"
        }, JobExecutionOrigin.RecurringRunNow);
    }

    internal static JobExecutionAdmission Scheduled(
        RecurringOccurrenceMaterialization materialization,
        JobExecutionTemplate template,
        int outstandingCount,
        int capacity)
    {
        var occurrence = materialization.ExpectedOccurrenceUtc.ToUniversalTime();
        var skipped = outstandingCount >= capacity;
        return new(new JobEnqueueRequest
        {
            InstanceId = materialization.InstanceId,
            SchedulerScopeKey = template.SchedulerScopeKey,
            OwnerKey = template.OwnerKey,
            JobKey = template.JobKey,
            AvailableAtUtc = occurrence,
            EnqueueReason = skipped
                ? $"Recurring occurrence {occurrence:O} skipped because the outstanding execution limit of {capacity} was reached"
                : $"Recurring occurrence {occurrence:O} materialized"
        }, JobExecutionOrigin.RecurringSchedule, template,
            skipped ? JobExecutionSkipReason.RecurringCapacityUnavailable : null);
    }

    internal JobExecutionTemplate CaptureTemplate(JobDefinition definition)
    {
        var request = Request;
        if (Origin == JobExecutionOrigin.Triggered && definition.IsDisabled)
        {
            throw new InvalidOperationException($"Job '{request.OwnerKey}/{request.JobKey}' is disabled.");
        }

        var template = definition.CreateExecutionTemplate();
        if (Origin == JobExecutionOrigin.Triggered)
        {
            if (template.JobType != JobType.Triggered)
            {
                throw new InvalidOperationException(
                    $"Job '{request.OwnerKey}/{request.JobKey}' is recurring and cannot be admitted through the triggered queue API.");
            }

            if (string.IsNullOrWhiteSpace(request.JobArgs))
            {
                throw new ArgumentException("Triggered job arguments cannot be empty.", nameof(request));
            }
        }
        else if (template.JobType != JobType.Recurring)
        {
            throw new InvalidOperationException(
                $"Job '{request.OwnerKey}/{request.JobKey}' is triggered and cannot be admitted through the recurring run-now API.");
        }

        return template;
    }

    internal JobExecutionInstance ResolveReplay(JobExecutionInstance existing, DateTimeOffset? initialAvailableAtUtc)
    {
        if (existing.Origin != Origin
            || existing.Template.OwnerKey != Request.OwnerKey
            || existing.Template.JobKey != Request.JobKey
            || existing.JobArgs != Request.JobArgs
            || existing.RecurringOccurrenceUtc != RecurringOccurrenceUtc
            || existing.SkipReason != SkipReason
            || (ScheduledTemplate is not null && existing.Template != ScheduledTemplate)
            || (Origin == JobExecutionOrigin.Triggered && Request.AvailableAtUtc is { } requested
                && requested != initialAvailableAtUtc))
        {
            throw new InvalidOperationException(
                $"Execution identifier '{Request.InstanceId}' was reused for a different enqueue request.");
        }

        return existing;
    }
}
