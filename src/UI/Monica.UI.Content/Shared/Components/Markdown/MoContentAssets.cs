namespace Monica.UI.Shared.Components.Markdown;

/// <summary>Document assets for standalone Markdown rendering. Diagram scripts are loaded on demand.</summary>
public static class MoContentAssets
{
    /// <summary>Logical static asset paths in cascade order. Resolve each through the consuming document's assets.</summary>
    public static IReadOnlyList<string> StyleSheets { get; } = Array.AsReadOnly<string>(
    [
        "_content/Monica.UI.Content/css/mo-content.css",
        "_content/Monica.UI.Content/Monica.UI.Content.bundle.scp.css"
    ]);
}
