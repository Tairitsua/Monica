using Microsoft.AspNetCore.Builder;

namespace Monica.Core.Modularity.Abstractions;

/// <summary>Places native ASP.NET Core middleware inside a single host's UseMonica call.</summary>
/// <remarks>
/// Each callback runs once during setup on the original builder. Callbacks at the same boundary
/// run in registration order, even when the host has no authentication or authorization module.
/// Configure synchronously and do not retain this object after setup.
/// </remarks>
public sealed class MonicaWebPipeline
{
    internal MonicaWebPipeline() { }

    internal Action<IApplicationBuilder>? BeforeRoutingActions { get; private set; }
    internal Action<IApplicationBuilder>? AfterRoutingActions { get; private set; }
    internal Action<IApplicationBuilder>? BeforeAuthorizationActions { get; private set; }

    /// <summary>Runs after the modules' pre-routing middleware and immediately before route matching.</summary>
    public void BeforeRouting(Action<IApplicationBuilder> configure) => BeforeRoutingActions += configure;

    /// <summary>Runs after routing, port checks and application admission, before Monica authentication.</summary>
    /// <remarks>Place native CORS here. Earlier admission rejections bypass this middleware.</remarks>
    public void AfterRouting(Action<IApplicationBuilder> configure) => AfterRoutingActions += configure;

    /// <summary>Runs after Monica authentication and before Monica authorization.</summary>
    /// <remarks>Use for identity enrichment or for native authentication when the host owns it.</remarks>
    public void BeforeAuthorization(Action<IApplicationBuilder> configure) => BeforeAuthorizationActions += configure;
}
