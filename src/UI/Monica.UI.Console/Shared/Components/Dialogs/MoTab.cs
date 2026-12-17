using Microsoft.AspNetCore.Components;

namespace Monica.UI.Shared.Components.Dialogs;

/// <summary>Declares one tab and its panel for MoTabs or MoSideSheet.TabPanels.</summary>
public sealed class MoTab : ComponentBase
{
    [CascadingParameter(Name = "MoTabDeclarations")] private List<MoTab> Declarations { get; set; } = null!;

    /// <summary>
    /// Stable panel identity for a dynamic list. Use a unique key to preserve component state when
    /// inserting or reordering panels. Without a key, the renderer retains panels by position
    /// and a pending activation requires the same label in that position. Use stable keys when
    /// labels can change or repeat in a dynamic list.
    /// </summary>
    [Parameter] public object? PanelKey { get; set; }

    /// <summary>Localized accessible tab name and default label.</summary>
    [Parameter, EditorRequired] public string Label { get; set; } = string.Empty;

    /// <summary>Custom visible tab label. Keep nested controls outside the tab button.</summary>
    [Parameter] public RenderFragment? LabelContent { get; set; }

    /// <summary>Optional trusted icon fragment from MoIcons.</summary>
    [Parameter] public string? Icon { get; set; }

    /// <summary>Optional count displayed next to the label.</summary>
    [Parameter] public int? Count { get; set; }

    /// <summary>Prevents activation by pointer or keyboard.</summary>
    [Parameter] public bool Disabled { get; set; }

    /// <summary>Content displayed in the associated panel.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <inheritdoc />
    protected override void OnInitialized() => Declarations.Add(this);
}
