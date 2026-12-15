namespace Monica.Modules;

/// <summary>Independent operational permissions for DependencyInjection.</summary>
public static class DependencyInjectionPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "DependencyInjection";
    /// <summary>Inspect dependency registrations and activation evidence.</summary>
    public const string View = "DependencyInjection.View";
}
