using Microsoft.AspNetCore.Http;
using Monica.Core.Results.Abstractions;

namespace Monica.Core.Execution.Http;

/// <summary>Starts optional request-owned tracing for an admitted HTTP operation.</summary>
public interface IApplicationEndpointTracing
{
    /// <summary>Opens a trace covering binding, execution, and response projection.</summary>
    IApplicationEndpointTrace Begin(HttpContext context, string operationId, string transportBindingId);
}

/// <summary>Records an HTTP operation's terminal outcome.</summary>
public interface IApplicationEndpointTrace
{
    /// <summary>Completes the trace and enriches an envelope when supplied before serialization.</summary>
    void Complete(IResultEnvelope? response = null);

    /// <summary>Records an escaping exception, including cancellation, before request unwinding.</summary>
    void Fail(Exception exception);
}
