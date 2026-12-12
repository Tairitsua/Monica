using Monica.DevOps.K8S.Models;

namespace Monica.DevOps.K8S.Abstractions;

/// <summary>Owns process-wide K8S provider settings for the running host.</summary>
public interface IK8SRuntimeConfigStore
{
    /// <summary>
    /// Returns a detached snapshot including the provider credential. Keep it in process.
    /// Use <see cref="Facades.K8SFacade.GetRuntimeConfigAsync"/> for client-facing reads.
    /// </summary>
    K8SRuntimeConfig GetCurrent();

    /// <summary>
    /// Atomically applies the password instruction and normalized settings, then returns the credential-free
    /// snapshot from that write. A blank password preserves the latest stored value unless explicitly cleared.
    /// A rejected write leaves the current configuration unchanged.
    /// </summary>
    K8SRuntimeConfigInfo Update(K8SRuntimeConfigUpdate update);
}
