using Monica.UI.Routing;

namespace Monica.UI.Hosting;

/// <summary>
/// Connects one optional document companion to a layout and to page actions in the same circuit.
/// A request prepares editable input only. The receiving view decides whether and when to submit it.
/// </summary>
public sealed class UICompanionHost
{
    /// <summary>Slot for the companion's launcher inside a participating layout.</summary>
    public static object LauncherSection { get; } = new();

    /// <summary>Alternate launcher when a layout removes its normal toolbar, such as in focus mode.</summary>
    public static object CompactLauncherSection { get; } = new();

    /// <summary>Slot for the active companion panel. The layout owns sizing and responsive presentation.</summary>
    public static object PanelSection { get; } = new();

    private object? _dock;
    private Func<UIPageContext, string, Task>? _prepare;

    /// <summary>Raised on changes to availability, layout ownership or open state.</summary>
    public event Action? Changed;

    /// <summary>Whether a companion is accepting page requests.</summary>
    public bool Available => _prepare is not null;

    /// <summary>Whether the current layout provides both companion slots.</summary>
    public bool HasDock => _dock is not null;

    /// <summary>Whether the layout should allocate space for the panel.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>Accessible label supplied by the mounted companion.</summary>
    public string Label { get; private set; } = "";

    /// <summary>Attaches a layout for this mount. Detach the same owner on disposal.</summary>
    public void AttachDock(object owner)
    {
        _dock = owner;
        Changed?.Invoke();
    }

    /// <summary>Releases the calling layout's slots without affecting a newer mount.</summary>
    public void DetachDock(object owner)
    {
        if (!ReferenceEquals(_dock, owner)) return;
        _dock = null;
        Changed?.Invoke();
    }

    /// <summary>Registers the document view after authorization. Pass null to unregister on disposal.</summary>
    public void Register(string label, Func<UIPageContext, string, Task>? prepare)
    {
        Label = label;
        _prepare = prepare;
        if (prepare is null) IsOpen = false;
        Changed?.Invoke();
    }

    /// <summary>Updates the layout after the companion opens, minimizes or transfers to a full workspace.</summary>
    public void SetOpen(bool open)
    {
        if (open == IsOpen) return;
        IsOpen = open;
        Changed?.Invoke();
    }

    /// <summary>Hands an immutable selection and proposed text to the document companion, if present.</summary>
    public Task PrepareAsync(UIPageContext page, string text) => _prepare?.Invoke(page, text) ?? Task.CompletedTask;
}
