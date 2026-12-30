namespace Monica.Core.Skills.Annotations;

/// <summary>
/// Declares a callable method on a skill, a registered tool source or a standalone server.
/// </summary>
[AttributeUsage(
    AttributeTargets.Method | AttributeTargets.Parameter,
    AllowMultiple = false,
    Inherited = false)]
public sealed class SkillToolAttribute : Attribute
{
    /// <summary>
    /// Optional script name override for methods. Parameters ignore this value.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Optional method or parameter description override used in generated AI tool metadata.
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Excludes the annotated method from AI tool registration. Parameters ignore this value.
    /// </summary>
    public bool Disabled { get; set; }

    /// <summary>
    /// Existing permission checked by the owning facade. Required for tool sources. Used for
    /// publication and discovery only. The method remains responsible for authorization.
    /// </summary>
    public string? Permission { get; set; }
}
