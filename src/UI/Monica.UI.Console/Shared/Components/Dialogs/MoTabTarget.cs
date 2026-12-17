namespace Monica.UI.Shared.Components.Dialogs;

internal readonly record struct MoTabTarget(int Index, object? PanelKey, string Label)
{
    public bool Matches(int index, object? panelKey, string label, bool disabled)
        => !disabled && (PanelKey is not null
            ? PanelKey.Equals(panelKey)
            : panelKey is null && Index == index && Label == label);
}
