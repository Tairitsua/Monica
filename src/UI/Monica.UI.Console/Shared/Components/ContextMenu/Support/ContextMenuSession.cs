using Monica.UI.Primitives;

namespace Monica.UI.Shared.Components.ContextMenu.Support;

/// <summary>
/// Renderer-owned cursor menu. An opening owns callbacks, a keyed presentation owns the native
/// popover. Refreshing items or moving the cursor invalidates old DOM events, not an admitted action.
/// </summary>
internal sealed class ContextMenuSession<TItem> : IDisposable
{
    private ContextMenuOpening<TItem>? _opening;
    private IReadOnlyList<ContextMenuItem<TItem>>? _lastItems;
    private long _callerRevision;
    private long _openingSequence;
    private long _presentationSequence;
    private bool _visible;
    private bool _dismissed;
    private bool _selecting;
    private bool _retired;

    public ContextMenuOpening<TItem>? RenderedOpening => _visible && !_dismissed ? _opening : null;

    public void SetParameters(
        bool visible,
        long openingRevision,
        MoPopoverPoint position,
        IReadOnlyList<ContextMenuItem<TItem>> items,
        TItem? context,
        Func<ContextMenuItem<TItem>, Task> itemSelected,
        Func<Task> closeRequested)
    {
        if (_retired) return;
        if (!visible)
        {
            _visible = false;
            return;
        }

        var changed = _opening is null || !ReferenceEquals(items, _lastItems)
            || !items.SequenceEqual(_opening.Items, ReferenceEqualityComparer.Instance)
            || !EqualityComparer<TItem?>.Default.Equals(context, _opening.Context);
        var admitted = !_visible || openingRevision != _callerRevision || (openingRevision == 0 && changed);
        if (admitted)
        {
            ++_openingSequence;
            _dismissed = false;
            _selecting = false;
        }

        if (admitted || changed || _opening?.Position != position) ++_presentationSequence;
        _opening = new(_openingSequence, _presentationSequence, position,
            admitted || changed ? items.ToArray() : _opening!.Items, context, itemSelected, closeRequested);
        _visible = true;
        _callerRevision = openingRevision;
        _lastItems = items;
    }

    public Task DismissAsync(ContextMenuOpening<TItem> opening)
    {
        if (RenderedOpening?.PresentationRevision != opening.PresentationRevision) return Task.CompletedTask;
        _dismissed = true;
        return opening.CloseRequested();
    }

    public async Task SelectAsync(ContextMenuOpening<TItem> opening, ContextMenuItem<TItem> item)
    {
        if (_selecting || RenderedOpening?.PresentationRevision != opening.PresentationRevision
            || item.Disabled || item.IsDivider || item.HasSubMenu) return;

        _selecting = true;
        try
        {
            if (item.OnClick is { } action) await action(opening.Context);
            if (!IsCurrent(opening)) return;
            await opening.ItemSelected(item);
            if (!IsCurrent(opening)) return;
            _dismissed = true;
            await opening.CloseRequested();
        }
        finally
        {
            if (_opening?.Id == opening.Id) _selecting = false;
        }
    }

    // A leaf can hide its own menu before its successful callbacks finish.
    private bool IsCurrent(ContextMenuOpening<TItem> opening) => !_dismissed && _opening?.Id == opening.Id;

    public void Dispose()
    {
        _retired = true;
        _opening = null;
        _lastItems = null;
    }
}

internal sealed record ContextMenuOpening<TItem>(
    long Id,
    long PresentationRevision,
    MoPopoverPoint Position,
    IReadOnlyList<ContextMenuItem<TItem>> Items,
    TItem? Context,
    Func<ContextMenuItem<TItem>, Task> ItemSelected,
    Func<Task> CloseRequested);
