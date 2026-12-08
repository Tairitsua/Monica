namespace Monica.BuildingBlocks.Annotations;

/// <summary>Declares the text for one language in the host's enum reference catalog.</summary>
/// <remarks>
/// Apply once per culture to an enum member. The reference catalog uses the first entry for each
/// culture and reads metadata without instantiating the attribute. Use <see cref="System.ComponentModel.DescriptionAttribute"/>
/// for an invariant description.
/// </remarks>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true)]
public sealed class EnumMemberDescriptionAttribute(string cultureName, string description) : Attribute
{
    /// <summary>Gets the language or culture name, such as <c>en</c> or <c>zh-CN</c>.</summary>
    public string CultureName { get; } = cultureName;

    /// <summary>Gets the catalog description for the named culture.</summary>
    public string Description { get; } = description;
}
