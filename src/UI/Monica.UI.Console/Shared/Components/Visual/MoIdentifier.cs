using Microsoft.AspNetCore.Components;

namespace Monica.UI.Shared.Components.Visual;

/// <summary>Renders diagnostic identifiers as selectable, HTML-encoded text.</summary>
public static class MoIdentifier
{
    /// <summary>
    /// Adds optional line breaks after path separators and at camel-case boundaries.
    /// The rendered text and clipboard selection keep the original characters.
    /// </summary>
    public static RenderFragment Wrap(string value) => builder =>
    {
        var start = 0;
        for (var i = 1; i < value.Length; i++)
        {
            var previous = value[i - 1];
            if (previous is not ('.' or '_' or '/' or '`' or '[') &&
                !(char.IsUpper(value[i]) && (char.IsLower(previous) || char.IsDigit(previous))))
                continue;

            builder.AddContent(0, value[start..i]);
            builder.AddMarkupContent(1, "<wbr>");
            start = i;
        }
        builder.AddContent(2, value[start..]);
    };
}
