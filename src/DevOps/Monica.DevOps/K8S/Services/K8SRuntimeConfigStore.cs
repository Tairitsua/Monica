using Microsoft.Extensions.Options;
using Monica.DevOps.K8S.Abstractions;
using Monica.DevOps.K8S.Exceptions;
using Monica.DevOps.K8S.Models;

namespace Monica.DevOps.K8S.Services;

public class K8SRuntimeConfigStore(IOptions<Modules.ModuleK8SOption> options) : IK8SRuntimeConfigStore
{
    private readonly object _syncRoot = new();
    private K8SRuntimeConfig _current = options.Value.RuntimeConfig.Clone().Normalize();

    public K8SRuntimeConfig GetCurrent()
    {
        lock (_syncRoot)
        {
            return _current.Clone();
        }
    }

    /// <inheritdoc />
    public K8SRuntimeConfigInfo Update(K8SRuntimeConfigUpdate update)
    {
        var clearPassword = update.ClearPassword;
        var next = update.Clone().Normalize();
        var hasReplacement = !string.IsNullOrWhiteSpace(next.Password);
        if (next.ResolvedExecutionNode.Length == 0)
            throw K8SOperationException.ExecutionNodeRequired();
        if (clearPassword && hasReplacement)
            throw K8SOperationException.PasswordUpdateConflict();

        lock (_syncRoot)
        {
            // Preserve the credential at commit time, even when the editor loaded an older snapshot.
            if (!hasReplacement)
                next.Password = clearPassword ? string.Empty : _current.Password;
            _current = next;
            return next.ToInfo();
        }
    }
}
