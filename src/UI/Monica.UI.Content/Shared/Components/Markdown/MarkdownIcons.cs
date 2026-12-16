using Microsoft.AspNetCore.Components;

namespace Monica.UI.Shared.Components.Markdown;

/// <summary>Small line drawings used by the content renderer. All path data comes from this assembly.</summary>
internal static class MarkdownIcons
{
    internal const string Copy = "M9 9H21V21H9ZM15 6V3H3V15H6";
    internal const string Check = "M4 12L10 18L20 6";
    internal const string Error = "M12 3L22 21H2ZM12 10V14M12 17V17.2";
    internal const string Workflow = "M3 4H10V10H3ZM14 14H21V20H14ZM6 10V17H14M10 7H18V14";
    internal const string Maximize = "M3 10V3H10M14 3H21V10M21 14V21H14M10 21H3V14M3 3L9 9M21 3L15 9M3 21L9 15M21 21L15 15";
    internal const string ZoomOut = "M17 10A7 7 0 1 1 3 10A7 7 0 1 1 17 10M15 15L21 21M7 10H13";
    internal const string ZoomIn = ZoomOut + "M10 7V13";
    internal const string Scan = "M3 8V3H8M16 3H21V8M21 16V21H16M8 21H3V16M7 8H17V16H7Z";
    internal const string Close = "M5 5L19 19M19 5L5 19";
    internal const string Focus = "M3 8V3H8M16 3H21V8M21 16V21H16M8 21H3V16M15 12A3 3 0 1 1 9 12A3 3 0 1 1 15 12";

    internal static RenderFragment Draw(string path, int size = 18, string? className = null) => builder =>
    {
        builder.OpenElement(0, "svg");
        builder.AddAttribute(1, "class", className ?? "mo-markdown-icon");
        builder.AddAttribute(2, "aria-hidden", "true");
        builder.AddAttribute(3, "width", size);
        builder.AddAttribute(4, "height", size);
        builder.AddAttribute(5, "viewBox", "0 0 24 24");
        builder.AddAttribute(6, "fill", "none");
        builder.AddAttribute(7, "stroke", "currentColor");
        builder.AddAttribute(8, "stroke-width", "1.8");
        builder.AddAttribute(9, "stroke-linecap", "round");
        builder.AddAttribute(10, "stroke-linejoin", "round");
        builder.OpenElement(11, "path");
        builder.AddAttribute(12, "d", path);
        builder.CloseElement();
        builder.CloseElement();
    };
}
