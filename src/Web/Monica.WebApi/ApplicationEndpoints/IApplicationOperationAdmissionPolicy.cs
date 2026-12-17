using Microsoft.AspNetCore.Http;
using Monica.ApplicationModel.Models;

namespace Monica.WebApi.ApplicationEndpoints;

/// <summary>Applies host-specific transport admission to a routed application operation.</summary>
/// <remarks>
/// A host can register one policy in request-scoped DI. Internal operations require a policy and deny access
/// with HTTP 403 when it is absent. Authentication of a calling service is independent of business authorization.
/// Inspect only request headers and transport metadata here. The body and form are reserved for admitted requests.
/// </remarks>
public interface IApplicationOperationAdmissionPolicy
{
    /// <summary>Returns an HTTP error status to deny admission, or null to admit the request.</summary>
    ValueTask<int?> GetRejectionStatusAsync(HttpContext context, ApplicationOperationDefinition operation,
        OperationHttpBinding binding, CancellationToken cancellationToken);

    /// <summary>Enters routing state for the admitted invocation. Register a scoped policy when carrying per-request state.</summary>
    IDisposable? EnterExecutionScope(Guid invocationId) => null;
}
