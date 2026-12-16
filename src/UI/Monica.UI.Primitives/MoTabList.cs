using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.JSInterop;

namespace Monica.UI.Primitives;

/// <summary>
/// Adds manual tablist navigation. The owner renders button tabs, their tab panels, aria-selected,
/// aria-controls and a single tab stop. Enter or Space activates the focused button normally.
/// </summary>
public sealed class MoTabList : ComponentBase, IAsyncDisposable
{
    private readonly BrowserBinding _binding = new();
    private readonly string _id = BrowserBinding.NewId();
    private IReadOnlyDictionary<string, object> _attributes = null!;

    [Inject] private IJSRuntime JS { get; set; } = null!;

    /// <summary>Bind the supplied attributes to the element containing the tab buttons.</summary>
    [Parameter, EditorRequired] public RenderFragment<IReadOnlyDictionary<string, object>> ChildContent { get; set; } = null!;

    /// <inheritdoc />
    protected override void OnInitialized() => _attributes = new Dictionary<string, object> { ["id"] = _id, ["role"] = "tablist" };

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, ChildContent, _attributes);

    /// <inheritdoc />
    protected override Task OnAfterRenderAsync(bool firstRender) =>
        firstRender ? _binding.AttachAsync(JS, "tabs", _id) : Task.CompletedTask;

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _binding.DisposeAsync();
}
