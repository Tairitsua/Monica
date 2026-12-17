using Microsoft.AspNetCore.Http;
using Monica.ChainTracing.Abstractions;
using Monica.ChainTracing.Extensions;
using Monica.ChainTracing.Models;
using Monica.ChainTracing.Services.Support;
using Monica.Core.Execution.Http;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;

namespace Monica.ChainTracing.Providers.AspNetCore;

internal sealed class ApplicationEndpointTracing(IChainTracing chainTracing, ChainResultMetadataAttacher attacher)
    : IApplicationEndpointTracing
{
    public IApplicationEndpointTrace Begin(HttpContext context, string operationId, string transportBindingId)
    {
        var scope = chainTracing.BeginScope(operationId, transportBindingId, type: EChainTracingType.HttpEndpoint);
        var chain = chainTracing.GetCurrentChain();
        // Exception handling runs outside the flow that created the AsyncLocal chain.
        context.Items[ChainTraceContext.HTTP_ITEM_KEY] = chain;
        return new Trace(context, scope, chain, attacher);
    }

    private sealed class Trace(HttpContext context, ChainTracingScope scope, ChainTraceContext? chain,
        ChainResultMetadataAttacher attacher) : IApplicationEndpointTrace
    {
        public void Complete(IResultEnvelope? response = null)
        {
            var success = response?.IsSuccess() ?? context.Response.StatusCode < StatusCodes.Status400BadRequest;
            var outcome = response?.Status.ToString() ?? $"HTTP {context.Response.StatusCode}";
            if (success) scope.EndWithSuccess(outcome);
            else scope.EndWithFailure(outcome);
            if (response is not null) attacher.Attach(chain, context, response);
            else chain?.MarkComplete();
        }

        public void Fail(Exception exception)
        {
            scope.EndWithException(exception);
            chain?.MarkComplete();
        }
    }
}
