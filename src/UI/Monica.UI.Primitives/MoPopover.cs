using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.JSInterop;

namespace Monica.UI.Primitives;

/// <summary>Coordinates in document space, such as the PageX and PageY of a context-menu event.</summary>
public readonly record struct MoPopoverPoint(double PageX, double PageY);

/// <summary>Bindings for a menu or an anchored popover and its trigger.</summary>
public class MoPopoverTarget
{
    internal MoPopoverTarget(string id, bool menu, bool nested, bool pending = false)
    {
        var trigger = new Dictionary<string, object>
        {
            ["id"] = id + "-trigger", ["aria-controls"] = id, ["aria-expanded"] = "false", ["data-mo-trigger"] = ""
        };
        if (menu) trigger["aria-haspopup"] = "menu";
        if (nested) trigger["role"] = "menuitem";
        if (pending) trigger["inert"] = true;
        Trigger = trigger;

        var popup = new Dictionary<string, object> { ["id"] = id, ["data-mo-popup"] = "" };
        if (menu) popup["role"] = "menu";
        Popup = popup;
    }

    /// <summary>
    /// Apply to a button. The interactive outer trigger owns inert until its local handlers are ready.
    /// Use disabled for business state. Use aria-disabled="true" to keep a pending trigger focusable
    /// without opening the menu. Callers still guard any independent click handlers.
    /// Submenu triggers are menu items and require tabindex="-1".
    /// </summary>
    public IReadOnlyDictionary<string, object> Trigger { get; }

    /// <summary>Apply to an element with popover="manual". Give menus a localized accessible name.</summary>
    public IReadOnlyDictionary<string, object> Popup { get; }
}

/// <summary>One root, its main popup, and independently identified nested menu targets.</summary>
public sealed class MoPopoverParts : MoPopoverTarget
{
    private readonly Dictionary<string, MoPopoverTarget> _branches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object> _root;

    internal MoPopoverParts(bool menu, MoPopoverPoint? at, bool interactive)
        : this(BrowserBinding.NewId(), menu, at, interactive) { }

    private MoPopoverParts(string id, bool menu, MoPopoverPoint? at, bool interactive)
        : base(id + "-popup", menu, nested: false, pending: interactive && at is null)
    {
        Id = id;
        _root = new() { ["id"] = id, ["data-mo-popover"] = id + "-popup" };
        if (at is not { } point) return;
        _root["data-mo-x"] = point.PageX.ToString(CultureInfo.InvariantCulture);
        _root["data-mo-y"] = point.PageY.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Creates the bindings for an anchored menu mounted by a browser-owned element.
    /// </summary>
    /// <remarks>
    /// Keep one set per menu. After the trigger and popup are attached, call <c>mount(root.id)</c>
    /// from <c>_content/Monica.UI.Primitives/popover.js</c>. The module releases handlers on removal.
    /// Use <see cref="MoPopover"/> instead when .NET needs to observe dismissal or own activation.
    /// </remarks>
    public static MoPopoverParts CreateMenu() => new(menu: true, at: null, interactive: true);

    internal string Id { get; }

    /// <summary>Apply to one stable ancestor containing all triggers and popovers.</summary>
    public IReadOnlyDictionary<string, object> Root => _root;

    /// <summary>Gets the pair for a stable, unique branch key within this menu.</summary>
    public MoPopoverTarget Submenu(string key)
    {
        if (!_branches.TryGetValue(key, out var target))
        {
            target = new MoPopoverTarget(BrowserBinding.NewId(), true, true);
            _branches.Add(key, target);
        }
        return target;
    }
}

/// <summary>
/// Binds caller-rendered popovers. Use type="button", tabindex="-1" and a menuitem, menuitemcheckbox or menuitemradio role for menu commands.
/// The caller owns aria-checked and selection state for checkable items.
/// Arrow navigation and transient open state stay in the browser. Keep the popup and trigger nodes stable.
/// </summary>
public sealed class MoPopover : ComponentBase, IAsyncDisposable
{
    private readonly BrowserBinding _binding = new();
    private MoPopoverParts _parts = null!;

    [Inject] private IJSRuntime JS { get; set; } = null!;
    [CascadingParameter(Name = "MoModuleResolver")] private string ModuleResolver { get; set; } = "import";

    /// <summary>Enables menu roles and keyboard handling. Choose the mode when mounting the component.</summary>
    [Parameter] public bool Menu { get; set; }

    /// <summary>Opens at a document position on mount, without a trigger. Key the component by opening when using this mode.</summary>
    [Parameter] public MoPopoverPoint? At { get; set; }

    /// <summary>Notifies the owner after Escape, an outside interaction, the outer trigger or a data-mo-popover-close button closes the popup.</summary>
    [Parameter] public EventCallback Dismissed { get; set; }

    /// <summary>Renders the popup and, for anchored use, its trigger.</summary>
    [Parameter, EditorRequired] public RenderFragment<MoPopoverParts> ChildContent { get; set; } = null!;

    /// <inheritdoc />
    protected override void OnInitialized() => _parts = new MoPopoverParts(Menu, At, RendererInfo.IsInteractive);

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, ChildContent, _parts);

    /// <inheritdoc />
    protected override Task OnAfterRenderAsync(bool firstRender) => firstRender
        ? _binding.AttachAsync(JS, "popover", _parts.Id,
            Dismissed.HasDelegate ? DotNetObjectReference.Create(this) : null, ModuleResolver)
        : Task.CompletedTask;

    /// <summary>Receives dismissal of this opening. Leaf actions belong to the caller.</summary>
    [JSInvokable]
    public Task NotifyDismissedAsync() => _binding.Retired ? Task.CompletedTask : Dismissed.InvokeAsync();

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _binding.DisposeAsync();
}
