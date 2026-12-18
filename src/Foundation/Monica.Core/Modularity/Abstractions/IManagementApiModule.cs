using Microsoft.AspNetCore.Routing;

namespace Monica.Core.Modularity.Abstractions;

/// <summary>
/// Contributes optional management routes when the host selects <c>UseManagementApi()</c>.
/// The module remains usable on a generic host without this selection.
/// </summary>
public interface IManagementApiModule : IWebModule
{
    /// <summary>
    /// Maps the module's management API once during <c>MapMonica()</c>. Declare access on each
    /// route or group with <c>RequirePermission</c>, <c>AuthorizeInFacade</c> or <c>AllowAnonymous</c>.
    /// </summary>
    /// <param name="endpoints">The module-owned group with the host's endpoint and tagging conventions.</param>
    void MapManagementApi(IEndpointRouteBuilder endpoints);
}
