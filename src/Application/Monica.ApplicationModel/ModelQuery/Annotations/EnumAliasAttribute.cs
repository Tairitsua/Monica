namespace Monica.ApplicationModel.ModelQuery.Annotations;

/// <summary>
/// Declares exact text aliases for an enum member accepted by ModelQuery.
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class EnumAliasAttribute(params string[] names) : Attribute
{
    /// <summary>
    /// Gets the accepted aliases for the annotated enum member.
    /// </summary>
    public string[] Names { get; } = names;
}
