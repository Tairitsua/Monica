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
        JobExecutionTemplate? scheduledTemplate = null)
    {
        Request = request;
        Origin = origin;
        ScheduledTemplate = scheduledTemplate;
    }

    internal JobEnqueueRequest Request { get; }
    internal JobExecutionOrigin Origin { get; }
    internal JobExecutionTemplate? ScheduledTemplate { get; }
    internal DateTimeOffset? RecurringOccurrenceUtc => ScheduledTemplate is null ? null : Request.AvailableAtUtc;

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
        JobExecutionTemplate template)
    {
        var occurrence = materialization.ExpectedOccurrenceUtc.ToUniversalTime();
        return new(new JobEnqueueRequest
        {
            InstanceId = materialization.InstanceId,
            SchedulerScopeKey = template.SchedulerScopeKey,
            OwnerKey = template.OwnerKey,
            JobKey = template.JobKey,
            AvailableAtUtc = occurrence,
            EnqueueReason = $"Recurring occurrence {occurrence:O} materialized"
        }, JobExecutionOrigin.RecurringSchedule, template);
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

            if (request.ExpectedJobArgsKey is { } expected && expected != template.JobArgsKey)
                throw new InvalidOperationException($"Job '{request.OwnerKey}/{request.JobKey}' has a different published argument contract.");

            if (template.JobArgsKey is null ? request.JobArgs is not null : string.IsNullOrWhiteSpace(request.JobArgs))
            {
                throw new ArgumentException("Payload does not match the triggered job contract.", nameof(request));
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
