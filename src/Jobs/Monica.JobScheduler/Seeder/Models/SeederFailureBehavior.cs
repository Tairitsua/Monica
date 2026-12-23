namespace Monica.JobScheduler.Seeder.Models;

/// <summary>
/// Controls how the scheduler responds after a seeder exhausts its configured attempts.
/// </summary>
public enum SeederFailureBehavior
{
    /// <summary>
    /// Uses the host-level default configured by <see cref="Monica.Modules.ModuleSeederOption"/>.
    /// </summary>
    Inherit,

    /// <summary>
    /// Records the failure, blocks dependent seeders, and continues scheduling independent work.
    /// </summary>
    ContinueAndRecord,

    /// <summary>
    /// Cancels remaining work in the owning role for this batch, or the entire batch for an unowned seeder.
    /// Only an explicit RoleCriticalResource declaration requests role quarantine.
    /// </summary>
    FailFast
}
