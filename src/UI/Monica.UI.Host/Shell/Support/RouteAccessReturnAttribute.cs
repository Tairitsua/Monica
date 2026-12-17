namespace Monica.UI.Shell.Support;

/// <summary>Names a registered workspace to offer when access to the annotated page is denied.</summary>
/// <remarks>The shell evaluates the return route's access policy before showing its link.</remarks>
/// <param name="route">The concrete app-local registered route, with or without a leading slash.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RouteAccessReturnAttribute(string route) : Attribute
{
    /// <summary>Gets the normalized target route, or null for a parameterized template that cannot be linked.</summary>
    public string? Route { get; } = PageRegistry.IsConcrete(route) ? route.Trim().Trim('/') : null;
}
