using Microsoft.Extensions.Logging;

namespace Monica.JobScheduler.Abstractions;

/// <summary>
/// Provides common scheduler job capabilities shared by recurring and triggered jobs.
/// </summary>
/// <remarks>
/// <see cref="RecordExecutionLogAsync"/> appends milestones and summaries to durable execution
/// history only while the scheduler is invoking the job. Inject a typed logger into the concrete
/// job when it also needs application logging.
/// </remarks>
public abstract class JobBase : IJobExecutionLogBindingTarget
{
    private JobExecutionLogWriter? _executionLogWriter;

    /// <summary>
    /// Writes a curated execution log entry into the current execution history.
    /// Use this for milestone and summary entries that should be visible from the execution detail view.
    /// This API is only available while the scheduler is actively running the current execution.
    /// </summary>
    /// <param name="message">Developer-facing message to append to the execution history.</param>
    /// <param name="logLevel">Optional severity prefix stored with the entry. Information does not add a prefix.</param>
    /// <param name="exception">Optional exception details appended after the message.</param>
    /// <param name="cancellationToken">Cancellation token for the persistence operation.</param>
    protected Task RecordExecutionLogAsync(
        string message,
        LogLevel logLevel = LogLevel.Information,
        Exception? exception = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message) && exception == null)
        {
            throw new ArgumentException("Either a message or an exception must be provided.", nameof(message));
        }

        var writer = _executionLogWriter
            ?? throw new InvalidOperationException(
                "Job execution history logging is only available while the current execution is running.");

        return writer.WriteAsync(message, logLevel, exception, cancellationToken);
    }

    void IJobExecutionLogBindingTarget.BindExecutionLogWriter(JobExecutionLogWriter writer)
    {
        _executionLogWriter = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    void IJobExecutionLogBindingTarget.ClearExecutionLogWriter()
    {
        _executionLogWriter = null;
    }
}
