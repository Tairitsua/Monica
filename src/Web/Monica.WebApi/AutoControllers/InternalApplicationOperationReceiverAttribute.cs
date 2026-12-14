using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace Monica.WebApi.AutoControllers;

/// <summary>Admits a trusted transport to internal application receivers, independently of business authorization.</summary>
/// <remarks>Register one implementation in host DI. Without one, internal HTTP requests return 403.
/// Validate the calling service, not just the forwarded end-user identity. Do not replace the caller principal.</remarks>
public interface IInternalApplicationOperationAdmissionPolicy
{
    /// <summary>Checks the incoming transport before model binding. Use the request cancellation token for asynchronous checks.</summary>
    ValueTask<bool> AdmitAsync(HttpContext context);
}

/// <summary>Marks generated internal receivers and enforces admission even when discovered by plain MVC.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class InternalApplicationOperationReceiverAttribute : Attribute, IAsyncAuthorizationFilter
{
    /// <inheritdoc />
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var policy = http.RequestServices.GetService<IInternalApplicationOperationAdmissionPolicy>();
        if (policy is null || !await policy.AdmitAsync(http))
            context.Result = new ObjectResult(new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Title = "Internal application transport admission denied."
            }) { StatusCode = StatusCodes.Status403Forbidden };
    }
}
