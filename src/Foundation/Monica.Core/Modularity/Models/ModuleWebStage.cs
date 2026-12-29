namespace Monica.Core.Modularity.Models;

/// <summary>
/// Identifies the ASP.NET Core pipeline stage at which a module contributes middleware.
/// </summary>
/// <remarks>
/// The host runs BeforeRouting, AfterRoutingAdmission, Authentication, Authorization and AfterAuthorization
/// in that order. The numeric values do not determine execution order.
/// </remarks>
public enum ModuleWebStage
{
    /// <summary>
    /// Runs before Monica calls <c>UseRouting()</c>.
    /// </summary>
    BeforeRouting,

    /// <summary>
    /// Runs after Monica authorization. Earlier admission or authorization rejections can short-circuit this stage.
    /// </summary>
    AfterAuthorization,

    /// <summary>
    /// Runs after matching and port checks, before the host calls <c>AfterRouting</c> and before authentication.
    /// </summary>
    AfterRoutingAdmission,

    /// <summary>Authenticates admitted requests after host post-routing middleware.</summary>
    Authentication,

    /// <summary>Applies authorization after the host has finished preparing the caller identity.</summary>
    Authorization
}
