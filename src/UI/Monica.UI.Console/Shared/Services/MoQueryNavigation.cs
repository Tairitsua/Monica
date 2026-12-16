using Microsoft.AspNetCore.Components;

namespace Monica.UI.Shared.Services;

/// <summary>
/// Composes rapid, same-page filter changes over the latest requested URL while Blazor Server
/// is waiting for the browser. Keep one instance per workbench and call <see cref="Observe"/>
/// on each location change. The workbench owns its navigation subscription.
/// </summary>
/// <param name="navigation">The current interactive renderer's navigation manager.</param>
public sealed class MoQueryNavigation(NavigationManager navigation)
{
    private readonly List<string> _pending = [];

    /// <summary>The last requested absolute URL, or the applied location after acknowledgement.</summary>
    public string Target => _pending.Count == 0 ? navigation.Uri : _pending[^1];

    /// <summary>
    /// Adds or replaces the supplied query values. Null removes a key.
    /// By default a new history entry is added. Use replace for in-place edits.
    /// </summary>
    public void Set(IReadOnlyDictionary<string, object?> values, bool replace = false)
        => NavigateTo(navigation.GetUriWithQueryParameters(Target, values), replace);

    /// <summary>
    /// Requests a workbench-specific URL composed from <see cref="Target"/>.
    /// Use only for accepted, same-page filters. Resolve any edit veto before calling this method.
    /// </summary>
    public void NavigateTo(string uri, bool replace = false)
    {
        var destination = navigation.ToAbsoluteUri(uri).AbsoluteUri;
        if (destination == Target) return;

        _pending.Add(destination);
        navigation.NavigateTo(destination, new NavigationOptions { ReplaceHistoryEntry = replace });
    }

    /// <summary>
    /// Observes an absolute URL from the router. Returns false for an intermediate acknowledgement.
    /// A browser navigation outside the pending sequence replaces the entire draft.
    /// </summary>
    public bool Observe(string location)
    {
        var index = _pending.IndexOf(location);
        if (index < 0) _pending.Clear();
        else _pending.RemoveRange(0, index + 1);
        return _pending.Count == 0;
    }
}
