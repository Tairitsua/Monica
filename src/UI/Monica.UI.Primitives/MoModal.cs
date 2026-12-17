using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.JSInterop;

namespace Monica.UI.Primitives;

/// <summary>Semantic bindings for one native modal. The caller owns its HTML, label, and visibility.</summary>
public sealed class MoModalParts
{
    private readonly Dictionary<string, object> _dialog;
    internal string Id { get; } = BrowserBinding.NewId();

    internal MoModalParts() => _dialog = new() { ["id"] = Id, ["data-mo-modal"] = "" };

    /// <summary>Spread on the dialog element with closedby="none" and an accessible name. Do not set open.</summary>
    public IReadOnlyDictionary<string, object> Dialog => _dialog;

    /// <summary>Spread on a type="button" control to request the same decision as Escape and backdrop clicks.</summary>
    public IReadOnlyDictionary<string, object> Close { get; } = new Dictionary<string, object> { ["data-mo-close"] = "" };

    internal void Configure(bool dismissible, bool dismissOnBackdrop, string? selector)
    {
        _dialog["data-mo-dismissible"] = dismissible ? "true" : "false";
        _dialog["data-mo-dismiss-backdrop"] = dismissOnBackdrop ? "true" : "false";
        if (selector is null) _dialog.Remove("data-mo-focus");
        else _dialog["data-mo-focus"] = selector;
    }
}

/// <summary>
/// Opens a caller-rendered native dialog when mounted. Remove the component to close it.
/// Keep the bound dialog node stable for this component's lifetime.
/// </summary>
public sealed class MoModal : ComponentBase, IAsyncDisposable
{
    private readonly BrowserBinding _binding = new();
    private readonly MoModalParts _parts = new();
    private bool _requesting;

    [Inject] private IJSRuntime JS { get; set; } = null!;

    /// <summary>Renders the dialog with the supplied bindings. Include all modal popovers in its subtree.</summary>
    [Parameter, EditorRequired] public RenderFragment<MoModalParts> ChildContent { get; set; } = null!;

    /// <summary>Allows user dismissal requests by default. Owner-initiated removal always closes the dialog.</summary>
    [Parameter] public bool Dismissible { get; set; } = true;

    /// <summary>Allow a backdrop click to request dismissal by default. Dismissible still gates every request.</summary>
    [Parameter] public bool DismissOnBackdrop { get; set; } = true;

    /// <summary>
    /// Optional selector within the dialog for initial focus, otherwise native autofocus applies.
    /// If the target is a mounting combobox or popover trigger, focus waits for it to become
    /// interactive unless the user has moved focus elsewhere in the meantime.
    /// </summary>
    [Parameter] public string? FocusSelector { get; set; }

    /// <summary>
    /// The owner removes the modal to accept a request, or leaves it mounted to decline.
    /// The browser releases the request lock after a disconnect or 15 seconds without a reply.
    /// No close request is replayed. Concurrent requests are ignored while this callback runs.
    /// </summary>
    [Parameter, EditorRequired] public EventCallback DismissRequested { get; set; }

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        _parts.Configure(Dismissible, DismissOnBackdrop, FocusSelector);
        builder.AddContent(0, ChildContent, _parts);
    }

    /// <inheritdoc />
    protected override Task OnAfterRenderAsync(bool firstRender) => firstRender
        ? _binding.AttachAsync(JS, "modal", _parts.Id, DotNetObjectReference.Create(this))
        : Task.CompletedTask;

    /// <summary>Receives an explicit user dismissal request for this mounted dialog.</summary>
    [JSInvokable]
    public async Task RequestDismissAsync(bool backdrop)
    {
        if (_binding.Retired || _requesting || !Dismissible || (backdrop && !DismissOnBackdrop)) return;
        _requesting = true;
        try { await DismissRequested.InvokeAsync(); }
        finally { _requesting = false; }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _binding.DisposeAsync();
}
