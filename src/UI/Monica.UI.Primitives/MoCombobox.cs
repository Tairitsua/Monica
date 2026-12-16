using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.JSInterop;

namespace Monica.UI.Primitives;

/// <summary>The server draft returned to the local interaction queue after one acknowledged intent.</summary>
public sealed record MoSelectionReply(bool Accepted, string? Key, string Label, long Revision);

/// <summary>
/// Binds an editable single selection to an immutable local catalog. Key this component by its draft
/// when switching editors. Only the optional bound commit control waits for selection acknowledgement.
/// </summary>
public sealed class MoCombobox<T> : ComponentBase, IAsyncDisposable
{
    private readonly BrowserBinding _binding = new();
    private MoComboboxParts<T> _parts = null!;
    private MoSelection<T>? _owner;
    private bool _processing;

    [Inject] private IJSRuntime JS { get; set; } = null!;

    /// <summary>The caller-owned selection for the lifetime of this component.</summary>
    [Parameter, EditorRequired] public MoSelection<T> State { get; set; } = null!;

    /// <summary>Renders all parts with localized labels and a review action for an uncertain reply.</summary>
    [Parameter, EditorRequired] public RenderFragment<MoComboboxParts<T>> ChildContent { get; set; } = null!;

    /// <summary>Runs once when the draft changes to a different, available entry.</summary>
    [Parameter] public EventCallback<MoChoice<T>> ValueChanged { get; set; }

    /// <summary>
    /// Runs for the matching acknowledged selection only. Perform authorization, persistence and
    /// any durable concurrency checks here. Do not also submit from a click handler on this control.
    /// </summary>
    [Parameter] public EventCallback<MoChoice<T>> CommitRequested { get; set; }

    /// <summary>
    /// Optional read-only reconciliation after a rejection or unknown reply. Losing the connection
    /// or waiting 15 seconds without acknowledgement can require review even when a write succeeds.
    /// Check durable operation status here. An interrupted call is never automatically retried.
    /// </summary>
    [Parameter] public EventCallback ReviewRequested { get; set; }

    /// <inheritdoc />
    protected override void OnInitialized() => _parts = new(RendererInfo.IsInteractive);

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        _owner ??= State;
        if (!ReferenceEquals(_owner, State))
            throw new InvalidOperationException("Key MoCombobox by its selection when switching editor instances.");
        _parts.Update(State);
        builder.AddContent(0, ChildContent, _parts);
    }

    /// <inheritdoc />
    protected override Task OnAfterRenderAsync(bool firstRender) => firstRender
        ? _binding.AttachAsync(JS, "combobox", _parts.Id, DotNetObjectReference.Create(this))
        : Task.CompletedTask;

    /// <summary>Applies one selection, review, or guarded commit from the mounted browser queue.</summary>
    [JSInvokable]
    public async Task<MoSelectionReply> DispatchAsync(string intent, string? key, long revision)
    {
        if (_binding.Retired || _processing) return Reply(false);
        _processing = true;
        try
        {
            switch (intent)
            {
                case "select" when key is not null && State.TrySelect(key, revision):
                    var selectedRevision = State.Revision;
                    if (selectedRevision != revision) await ValueChanged.InvokeAsync(State.Current!);
                    return Reply(selectedRevision == State.Revision);
                case "review":
                    await ReviewRequested.InvokeAsync();
                    return Reply(true);
                case "commit" when CommitRequested.HasDelegate && State.Capture(key, revision) is { } selected:
                    await CommitRequested.InvokeAsync(selected);
                    return Reply(true);
                default:
                    return Reply(false);
            }
        }
        finally
        {
            _processing = false;
            if (!_binding.Retired) StateHasChanged();
        }
    }

    private MoSelectionReply Reply(bool accepted) => new(accepted, State.Key, State.Label, State.Revision);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _binding.DisposeAsync();
}
