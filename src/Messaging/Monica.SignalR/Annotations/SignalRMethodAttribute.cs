namespace Monica.SignalR.Annotations;

/// <summary>Includes a method in SignalR Swagger documentation and optionally describes it.</summary>
/// <param name="name">Synthetic method name; defaults to the CLR method name.</param>
/// <param name="summary">Optional operation summary.</param>
/// <param name="description">Optional operation description.</param>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SignalRMethodAttribute(
    string? name = null,
    string? summary = null,
    string? description = null) : Attribute
{
    /// <summary>Gets the optional synthetic method name.</summary>
    public string? Name { get; } = name;

    /// <summary>Gets the optional operation summary.</summary>
    public string? Summary { get; } = summary;

    /// <summary>Gets the optional operation description.</summary>
    public string? Description { get; } = description;
}
