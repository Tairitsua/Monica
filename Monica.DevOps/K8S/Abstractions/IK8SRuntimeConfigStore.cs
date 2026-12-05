using Monica.DevOps.K8S.Models;

namespace Monica.DevOps.K8S.Abstractions;

public interface IK8SRuntimeConfigStore
{
    /// <summary>
    /// Returns a detached snapshot whose mutation does not change the stored configuration. The snapshot carries
    /// the SSH password, so keep it in process and do not return it to API or UI callers. Reads for them go
    /// through <see cref="Facades.K8SFacade.GetRuntimeConfigAsync"/>, which returns a view without the password.
    /// </summary>
    K8SRuntimeConfig GetCurrent();

    /// <summary>
    /// Replaces the running application's configuration with an owned copy of the supplied value.
    /// </summary>
    void Update(K8SRuntimeConfig runtimeConfig);

    /// <summary>
    /// Applies <paramref name="update"/> to the stored configuration as one atomic step and returns a detached
    /// snapshot of the result. An update that keeps the password uses the password stored at that step, so a
    /// concurrent save cannot put an older password back.
    /// </summary>
    /// <remarks>
    /// Implementations apply the update through <see cref="K8SRuntimeConfigUpdate.ApplyTo"/> under the same
    /// exclusion as <see cref="GetCurrent"/> and <see cref="Update(K8SRuntimeConfig)"/>. A rejected update leaves
    /// the stored configuration unchanged. The returned snapshot carries the SSH password like
    /// <see cref="GetCurrent"/> does.
    /// </remarks>
    K8SRuntimeConfig Update(K8SRuntimeConfigUpdate update);
}
