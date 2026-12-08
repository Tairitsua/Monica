using Monica.DevOps.K8S.Models;

namespace Monica.DevOps.K8S.Abstractions;

public interface IK8SProvider
{
    /// <summary>Executes kubectl against the selected Kubernetes connection.</summary>
    /// <param name="runtimeConfig">The configuration for this command. Use <see cref="K8SRuntimeConfig.ResolvedExecutionNode"/> to connect.</param>
    /// <param name="kubectlArguments">The arguments following the kubectl executable.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The unmodified standard output from kubectl.</returns>
    Task<string> ExecuteKubectlAsync(K8SRuntimeConfig runtimeConfig, string kubectlArguments, CancellationToken cancellationToken = default);
}
