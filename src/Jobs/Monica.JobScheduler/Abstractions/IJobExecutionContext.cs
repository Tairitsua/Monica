using Microsoft.Extensions.Logging;
using Monica.JobScheduler.Models;

namespace Monica.JobScheduler.Abstractions;

/// <summary>Scoped to one attempt. Do not retain this object or use it after ExecuteAsync returns.</summary>
public interface IJobExecutionContext
{
    /// <summary>Durable execution identity, shared across retries.</summary>
    string InstanceId { get; }

    /// <summary>Appends a fenced history entry for the current attempt.</summary>
    Task RecordExecutionLogAsync(string message, LogLevel logLevel = LogLevel.Information,
        Exception? exception = null, CancellationToken cancellationToken = default);
}

internal sealed class JobExecutionScope : IJobExecutionContext
{
    internal JobExecutionContext? Current { get; set; }

    private JobExecutionContext Attempt => Current
        ?? throw new InvalidOperationException("Execution history is available only inside a running job.");

    public string InstanceId => Attempt.InstanceId;

    public Task RecordExecutionLogAsync(string message, LogLevel logLevel = LogLevel.Information,
        Exception? exception = null, CancellationToken cancellationToken = default) =>
        Attempt.RecordExecutionLogAsync(message, logLevel, exception, cancellationToken);
}
