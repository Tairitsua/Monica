using Monica.Core.Results.Abstractions;

namespace Monica.Core.Execution.Http;

/// <summary>Records outgoing calls within the current diagnostic chain, when present.</summary>
public interface IRemoteCallTracing
{
    /// <summary>Opens a node for one attempt. A call outside a chain returns no scope.</summary>
    IRemoteCallTrace? Begin(string operation, string service);
}

/// <summary>Completes a single outgoing call at the transport boundary.</summary>
public interface IRemoteCallTrace
{
    /// <summary>Captures the decoded downstream envelope before its caller can replace or discard it.</summary>
    void Complete(IResultEnvelope result);

    /// <summary>Records a local failure without inferring that the target executed the operation.</summary>
    void Fail(string reason, Exception? exception = null);
}
