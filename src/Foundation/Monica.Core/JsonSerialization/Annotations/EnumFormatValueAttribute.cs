namespace Monica.Core.JsonSerialization.Annotations;

/// <summary>
/// Specifies a nonempty, case-sensitive value such as "V/F" for JSON and database operations.
/// Ordinary enum names and numeric strings take precedence when reading. Empty aliases are ignored.
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class EnumFormatValueAttribute : Attribute
{
    /// <summary>
    /// Gets the formatted value to use for this enum field.
    /// </summary>
    public string FormattedValue { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="EnumFormatValueAttribute"/> class with a specified formatted value.
    /// </summary>
    /// <param name="formattedValue">The formatted value to use for the enum field.</param>
    public EnumFormatValueAttribute(string formattedValue)
    {
        FormattedValue = formattedValue ?? throw new ArgumentNullException(nameof(formattedValue));
    }
} 
