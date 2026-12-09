using Microsoft.AspNetCore.Http;

namespace Monica.WebApi.Swagger.Abstractions;

/// <summary>Contributes a request-scoped admission check to OpenAPI document endpoints. All registered checks must allow access.</summary>
public interface ISwaggerEndpointAccessAuthorizer
{
    /// <summary>Checks the HTTP principal before OpenAPI generation or serialization begins.</summary>
    Task<bool> IsAuthorizedAsync(HttpContext httpContext, CancellationToken cancellationToken = default);
}
