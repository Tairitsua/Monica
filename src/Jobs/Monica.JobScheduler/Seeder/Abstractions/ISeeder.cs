namespace Monica.JobScheduler.Seeder.Abstractions;

/// <summary>
/// Defines one finite, idempotent seed operation executed after the host has started.
/// </summary>
public interface ISeeder
{
    /// <summary>
    /// Executes one seed attempt through Monica's automatic-transaction execution pipeline.
    /// </summary>
    /// <remarks>Explicit reruns must keep the previous result usable until a replacement succeeds.
    /// Applications must coordinate destructive refreshes and guard access to external state themselves.</remarks>
    /// <param name="cancellationToken">
    /// Signals that the host is stopping or that another Seeder activated the FailFast run policy. A FailFast
    /// cancellation aborts only the current Seeder run; implementations must not infer that the host is stopping.
    /// </param>
    Task SeedAsync(CancellationToken cancellationToken);
}
