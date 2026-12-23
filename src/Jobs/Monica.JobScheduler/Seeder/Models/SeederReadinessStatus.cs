namespace Monica.JobScheduler.Seeder.Models;

/// <summary>
/// Describes how the current Seeder run contributes to application readiness.
/// </summary>
public enum SeederReadinessStatus
{
    /// <summary>No Seeder state currently prevents readiness or reports degradation.</summary>
    Healthy,

    /// <summary>Startup requirements are satisfied, but a latest execution failed, was blocked or was cancelled.</summary>
    Degraded,

    /// <summary>An automatic required seeder has yet to initialize.</summary>
    Unhealthy
}
