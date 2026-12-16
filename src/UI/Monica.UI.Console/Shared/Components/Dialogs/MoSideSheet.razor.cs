using Microsoft.AspNetCore.Components;

namespace Monica.UI.Shared.Components.Dialogs;

/// <summary>
/// Modal evidence panel with a stationary header, optional tabs and one scrolling body.
/// Bind Open inline or render as the root of a MoDialogs session. The caller owns business work.
/// </summary>
public partial class MoSideSheet
{
    /// <summary>Stationary content below the heading, such as a toolbar.</summary>
    [Parameter] public RenderFragment? HeaderContent { get; set; }

    /// <summary>Ordered MoTab declarations used instead of ChildContent.</summary>
    [Parameter] public RenderFragment? TabPanels { get; set; }

    /// <summary>Additional evidence marks beside the tab choices.</summary>
    [Parameter] public RenderFragment? TabAccessory { get; set; }

    /// <summary>Initial tab index, or controlled selection when ActiveTabIndexChanged is supplied. Defaults to zero.</summary>
    [Parameter] public int ActiveTabIndex { get; set; }

    /// <summary>Notifies the owner of a tab selection.</summary>
    [Parameter] public EventCallback<int> ActiveTabIndexChanged { get; set; }

    /// <summary>Alternate width while expanded. The viewport still caps the width.</summary>
    [Parameter] public string? ExpandedWidth { get; set; }

    /// <summary>Use the alternate width without recreating the dialog or resetting focus.</summary>
    [Parameter] public bool Expanded { get; set; }

    /// <summary>Use compact padding in the identity and scrolling body.</summary>
    [Parameter] public bool Compact { get; set; }

    /// <summary>Align the stationary header and tab bar with the heading and body gutters.</summary>
    [Parameter] public bool InsetHeader { get; set; }

    /// <summary>Wrap a short tab list instead of scrolling horizontally.</summary>
    [Parameter] public bool WrapTabs { get; set; }

    /// <summary>Use a compact tonal fill for the selected tab.</summary>
    [Parameter] public bool TonalTabs { get; set; }

    /// <summary>Focus the enabled Close button on opening. Takes precedence over FocusSelector.</summary>
    [Parameter] public bool FocusCloseOnOpen { get; set; }

    /// <summary>Focus the stationary heading on opening. Takes precedence over FocusCloseOnOpen.</summary>
    [Parameter] public bool FocusHeadingOnOpen { get; set; }

    private string? InitialFocusSelector => FocusHeadingOnOpen ? ".mo-side-sheet-identity"
        : FocusCloseOnOpen && CanDismiss ? ".mo-side-sheet-close" : FocusSelector;

    private string SheetWidth => (Expanded ? ExpandedWidth : null) ?? RequestedWidth ?? "480px";

    private string SheetClass => string.Join(' ', new[]
    {
        "mo-side-sheet", Class,
        Compact ? "mo-side-sheet--compact" : null,
        InsetHeader ? "mo-side-sheet--inset-header" : null,
        WrapTabs ? "mo-side-sheet--wrap-tabs" : null,
        TonalTabs ? "mo-side-sheet--tonal-tabs" : null,
        TabAccessory is not null ? "mo-side-sheet--tab-accessory" : null
    }.Where(name => name is not null));
}
