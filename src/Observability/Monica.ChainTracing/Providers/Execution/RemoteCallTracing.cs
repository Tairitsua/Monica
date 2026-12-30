using Monica.ChainTracing.Abstractions;
using Monica.ChainTracing.Extensions;
using Monica.ChainTracing.Models;
using Monica.ChainTracing.Services.Support;
using Monica.Core.Execution.Http;
using Monica.Core.Results.Abstractions;

namespace Monica.ChainTracing.Providers.Execution;

/// <summary>One node per outgoing attempt, independent of how its caller projects the result.</summary>
internal sealed class RemoteCallTracing(IChainTracing tracing) : IRemoteCallTracing
{
    public IRemoteCallTrace? Begin(string operation, string service)
    {
        if (tracing.GetCurrentChain() is not { } chain) return null;

        var scope = tracing.BeginScope(operation, service, type: EChainTracingType.RemoteService);
        if (chain.NodeMap.TryGetValue(scope.TraceId, out var node)) node.RemoteService = service;
        return new Attempt(scope);
    }

    private sealed class Attempt(ChainTracingScope scope) : IRemoteCallTrace
    {
        public void Complete(IResultEnvelope result)
        {
            scope.MergeRemoteChain(result);
            if (result.IsSuccessfulForTrace()) scope.EndWithSuccess(result.Status.ToString());
            else scope.EndWithFailure(result.Status.ToString());
        }

        public void Fail(string reason, Exception? exception)
        {
            if (exception is null) scope.EndWithFailure(reason);
            else scope.EndWithException(exception, reason);
        }
    }
}
