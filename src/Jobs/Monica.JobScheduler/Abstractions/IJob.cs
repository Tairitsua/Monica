namespace Monica.JobScheduler.Abstractions;

/// <summary>A parameterless job. A CronSchedule makes it recurring, otherwise enqueue it explicitly.</summary>
public interface IJob
{
    /// <summary>Runs once in a dedicated service scope. Observe cancellation and finish cleanup before returning.</summary>
    Task ExecuteAsync(CancellationToken cancellationToken);
}

/// <summary>A triggered job with a serialized payload. Multiple jobs may accept the same payload type.</summary>
public interface IJob<in TArgs> where TArgs : class
{
    /// <summary>Runs once with the immutable payload captured on enqueue.</summary>
    Task ExecuteAsync(TArgs parameters, CancellationToken cancellationToken);
}
