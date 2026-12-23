using Monica.JobScheduler.Seeder.Models;

namespace Monica.JobScheduler.Seeder.Abstractions;

/// <summary>
/// Exposes the current host-owned seeder state without permitting consumers to mutate scheduler state.
/// </summary>
public interface ISeederState
{
    /// <summary>
    /// Captures one internally consistent snapshot of every discovered seeder.
    /// </summary>
    SeederStateSnapshot GetSnapshot();

    /// <summary>
    /// Returns true once this seeder has completed successfully in this process, including during or after
    /// a failed refresh. Unknown types return false. Checking never starts work.
    /// </summary>
    bool IsInitialized(Type seederType);
}
