using System.ComponentModel;
using System.Reflection;

namespace Monica.Core.Localization;

/// <summary>Display labels supplied by enum authors for modules and application metadata.</summary>
public static class EnumDescriptionExtensions
{
    /// <summary>Reads the description, falling back to the enum name unless the caller requests null.</summary>
    public static string? GetDescription(this Enum value, bool notReturnDefaultEnum = false)
    {
        var name = value.ToString();
        var description = value.GetType().GetField(name)?.GetCustomAttribute<DescriptionAttribute>();
        return description?.Description ?? (notReturnDefaultEnum ? null : name);
    }
}
