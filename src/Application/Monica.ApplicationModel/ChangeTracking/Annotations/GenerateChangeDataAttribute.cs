namespace Monica.ApplicationModel.ChangeTracking.Annotations;

/// <summary>
/// Customizes the change data generated for a tracked entity.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class GenerateChangeDataAttribute : Attribute
{
    /// <summary>
    /// The generated type's namespace. Defaults to the entity's namespace.
    /// </summary>
    public string? Namespace { get; set; }

    /// <summary>
    /// The generated class name. Defaults to <c>{EntityName}ChangeDataGen</c>.
    /// </summary>
    public string? ClassName { get; set; }

    /// <summary>
    /// Whether to include debug comments in the generated source. Defaults to false.
    /// </summary>
    public bool IncludeDebugInfo { get; set; } = false;
}