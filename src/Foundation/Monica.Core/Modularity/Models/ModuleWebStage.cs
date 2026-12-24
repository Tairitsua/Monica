namespace Monica.Core.Modularity.Models;

/// <summary>
/// Identifies the named ASP.NET Core routing boundary at which a module contributes middleware.
/// </summary>
public enum ModuleWebStage
{
    /// <summary>
    /// Runs before Monica calls <c>UseRouting()</c>.
    /// </summary>
    BeforeRouting,

    /// <summary>
    /// Runs after the host pipeline callbacks and Monica authorization.
    /// </summary>
    AfterRouting,

    /// <summary>
    /// Runs immediately after routing, before regular post-routing middleware can read the request body.
    /// </summary>
    AfterRoutingAdmission,

    /// <summary>Authenticates admitted requests after host post-routing middleware.</summary>
    Authentication,

    /// <summary>Applies authorization after the host has finished preparing the caller identity.</summary>
    Authorization
}
