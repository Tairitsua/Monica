using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Monica.Core.Authorization.Models;
using Monica.UI.Hosting;

namespace Monica.UI.Shell.Models;

/// <summary>The catalog rule that admits a component before any caller-specific checks.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PageAdmissionKind>))]
public enum PageAdmissionKind
{
    /// <summary>A built-in error or not-found page.</summary>
    System,
    /// <summary>The host selected the component's assembly for the Product document.</summary>
    ProductAssembly,
    /// <summary>The host or a module registered the exact component for the Console document.</summary>
    RegisteredConsole,
    /// <summary>The host has no admission for this component.</summary>
    Unregistered
}

/// <summary>A catalog permission and the effective rule and resource mode compiled at startup.</summary>
public sealed record PagePermissionExplanation(
    string Name,
    [property: JsonConverter(typeof(JsonStringEnumConverter<PermissionRuleKind>))] PermissionRuleKind RuleKind,
    [property: JsonConverter(typeof(JsonStringEnumConverter<PermissionResourceMode>))] PermissionResourceMode ResourceMode);

/// <summary>A concrete navigation entry with its effective resource keys or literal text, independent of culture.</summary>
public sealed record PageNavigationDestination(
    string Route,
    string Href,
    string CategoryId,
    int Order,
    string? Icon,
    string DisplayNameKeyOrText,
    string? DisplayNameResourceTypeName,
    string? DescriptionKeyOrText,
    string? DescriptionResourceTypeName);

/// <summary>Portable page registration and attribute evidence. This contains no caller-specific access decision.</summary>
public sealed record PageExplanation
{
    /// <summary>The component's short type name.</summary>
    public required string ComponentName { get; init; }
    /// <summary>The component's fully qualified type name.</summary>
    public required string ComponentFullName { get; init; }
    /// <summary>The defining assembly's simple name.</summary>
    public required string AssemblyName { get; init; }
    /// <summary>The contributing module's portable ID, or null without a module-owned registration.</summary>
    public string? OwnerModuleId { get; init; }
    /// <summary>How this host admits the component.</summary>
    public PageAdmissionKind AdmissionKind { get; init; }
    /// <summary>The owning document, or null for system and unregistered components.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<UISurface>))]
    public UISurface? Surface { get; init; }
    /// <summary>Whether this host enables the component independently of authorization.</summary>
    public bool IsEnabled { get; init; }
    /// <summary>Normalized Razor templates without surrounding slashes, including aliases and parameterized routes.</summary>
    public ImmutableArray<string> DeclaredRoutes { get; init; } = [];
    /// <summary>The registered concrete default destination, if any.</summary>
    public string? PrimaryRoute { get; init; }
    /// <summary>All catalog permissions that must pass, including for anonymous pages.</summary>
    public ImmutableArray<PagePermissionExplanation> RequiredPermissions { get; init; } = [];
    /// <summary>Whether anonymous metadata bypasses ASP.NET Core authorization policies.</summary>
    public bool AllowsAnonymous { get; init; }
    /// <summary>Explicit policy names from inherited authorization attributes, excluding default and fallback policies.</summary>
    public ImmutableArray<string> AuthorizePolicies { get; init; } = [];
    /// <summary>Distinct role names declared on authorization attributes.</summary>
    public ImmutableArray<string> AuthorizeRoles { get; init; } = [];
    /// <summary>Distinct authentication scheme names declared on authorization attributes.</summary>
    public ImmutableArray<string> AuthorizeAuthenticationSchemes { get; init; } = [];
    /// <summary>Whether any attribute supplies additional requirements, without invoking the supplier.</summary>
    public bool HasAdditionalRequirements { get; init; }
    /// <summary>Registered navigation entries in catalog order before caller-specific filtering.</summary>
    public ImmutableArray<PageNavigationDestination> NavigationDestinations { get; init; } = [];
    /// <summary>The effective focus scope, or null without a page registration.</summary>
    public string? FocusScope { get; init; }
    /// <summary>Whether navigation is initially hidden.</summary>
    public bool DefaultFocusMode { get; init; }
    /// <summary>The configured home priority, or null when excluded from selection.</summary>
    public int? HomePriority { get; init; }
}
