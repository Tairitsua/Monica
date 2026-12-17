using System.Globalization;
using Attributes = System.Collections.Generic.IReadOnlyDictionary<string, object>;

namespace Monica.UI.Primitives;

/// <summary>One caller-rendered option. Use Choice.Key as the Razor key and retain the supplied metadata.</summary>
public sealed record MoChoiceBinding<T>(MoChoice<T> Choice, Attributes Attributes);

/// <summary>Stable, event-free bindings for one editable, single-selection combobox.</summary>
public sealed class MoComboboxParts<T>
{
    private readonly Dictionary<string, object> _root;
    private IReadOnlyList<MoChoice<T>>? _catalog;
    private long _revision = -1;

    internal string Id { get; } = BrowserBinding.NewId();

    internal MoComboboxParts(bool interactive)
    {
        _root = new() { ["id"] = Id, ["data-mo-combo"] = "" };
        if (interactive) _root["inert"] = true;
        var listId = Id + "-list";
        Input = new Dictionary<string, object>
        {
            ["id"] = Id + "-input", ["role"] = "combobox", ["aria-autocomplete"] = "list",
            ["aria-controls"] = listId, ["aria-expanded"] = "false", ["data-mo-input"] = ""
        };
        List = new Dictionary<string, object> { ["role"] = "listbox", ["id"] = listId, ["data-mo-list"] = "" };
        Toggle = new Dictionary<string, object> { ["aria-controls"] = listId, ["aria-expanded"] = "false", ["data-mo-toggle"] = "" };
    }

    /// <summary>
    /// Bind to the stable ancestor of the selection and its optional guarded action.
    /// This root owns inert until its handlers are ready. Use disabled for business state.
    /// </summary>
    public Attributes Root => _root;

    /// <summary>Apply to a labeled text input. The browser owns the current filter text.</summary>
    public Attributes Input { get; }

    /// <summary>Apply to the type="button" list toggle, with tabindex="-1" and a localized label.</summary>
    public Attributes Toggle { get; }

    /// <summary>Apply to a labeled popover="manual" listbox.</summary>
    public Attributes List { get; }

    /// <summary>Bind each entry to a non-focusable listbox option. Never override the hidden state in CSS.</summary>
    public IReadOnlyList<MoChoiceBinding<T>> Options { get; private set; } = [];

    /// <summary>Optional initially hidden description for an empty filter result.</summary>
    public Attributes Empty { get; } = new Dictionary<string, object> { ["data-mo-empty"] = "" };

    /// <summary>
    /// Apply to a type="button" whose write runs exclusively via CommitRequested.
    /// The controller makes it inert for an empty, unavailable, or unconfirmed selection.
    /// Guard any additional write conditions with disabled and recheck them in the callback.
    /// </summary>
    public Attributes Commit { get; } = new Dictionary<string, object> { ["data-mo-commit"] = "" };

    /// <summary>Bind to an initially hidden notice containing localized reconciliation instructions.</summary>
    public Attributes Unconfirmed { get; } = new Dictionary<string, object> { ["data-mo-unconfirmed"] = "" };

    /// <summary>Bind to the type="button" in Unconfirmed that reads back the server draft without saving.</summary>
    public Attributes Review { get; } = new Dictionary<string, object> { ["data-mo-review"] = "" };

    internal void Update(MoSelection<T> state)
    {
        if (_revision == state.Revision) return;
        _revision = state.Revision;
        _root["data-mo-revision"] = _revision.ToString(CultureInfo.InvariantCulture);
        _root["data-mo-key"] = state.Key ?? string.Empty;
        _root["data-mo-label"] = state.Label;
        _root["data-mo-valid"] = state.Key is null || state.Current is { Disabled: false } ? "true" : "false";
        if (ReferenceEquals(_catalog, state.Choices)) return;
        _catalog = state.Choices;
        Options = [.. _catalog.Select((item, index) => new MoChoiceBinding<T>(item, new Dictionary<string, object>
        {
            ["id"] = $"{Id}-item-{index}", ["role"] = "option", ["aria-selected"] = "false",
            ["aria-disabled"] = item.Disabled ? "true" : "false", ["data-mo-option"] = item.Key,
            ["data-mo-label"] = item.Label
        }))];
    }
}
