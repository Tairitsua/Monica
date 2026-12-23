namespace Monica.JobScheduler.Seeder.Models;

/// <summary>
/// Defines whether a seeder contributes to application readiness.
/// </summary>
public enum SeederCriticality
{
    /// <summary>
    /// Uses the host-level default configured by <see cref="Monica.Modules.ModuleSeederOption"/>.
    /// </summary>
    Inherit,

    /// <summary>
    /// Gates automatic startup until the first successful initialization in this process.
    /// </summary>
    Required,

    /// <summary>
    /// Reports degradation on failure. A required dependent still needs this prerequisite to initialize.
    /// </summary>
    Optional
}
