using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Monica.Core.Modularity.Diagnostics.Models;

namespace Monica.Core.UI.UIModuleSystem.Support;

/// <summary>Reads and updates the URL-backed controls and selection of the module workbench.</summary>
public sealed class ModuleWorkbenchRoute
{
    internal const string Root = "module-system-dashboard";
    private readonly NavigationManager _navigation;
    private readonly Uri _location;
    private readonly Dictionary<string, Microsoft.Extensions.Primitives.StringValues> _query;

    internal ModuleWorkbenchRoute(NavigationManager navigation)
    {
        _navigation = navigation;
        _location = navigation.ToAbsoluteUri(navigation.Uri);
        _query = QueryHelpers.ParseQuery(_location.Query);
        var relative = navigation.ToBaseRelativePath(_location.GetLeftPart(UriPartial.Path));
        var section = relative.TrimEnd('/').Split('/').Last();
        Section = ModuleSystemWorkbenchSectionExtensions.Parse(section);
    }

    internal ModuleSystemWorkbenchSection Section { get; }
    internal string? ModuleId => Get("module");
    internal int TabIndex => Array.IndexOf(Tabs, Get("tab")) is var index && index >= 0 ? index : 0;
    internal static readonly string[] Tabs = ["summary", "timing", "dependencies", "options", "findings"];

    internal string? Get(string key) => _query.TryGetValue(key, out var value)
        && value.Count == 1 && !string.IsNullOrWhiteSpace(value[0]) ? value[0] : null;

    internal string Choice(string key, string fallback, params string[] options) =>
        Get(key) is { } value && options.Contains(value, StringComparer.Ordinal) ? value : fallback;

    internal int Number(string key, int fallback, int minimum = 1, int maximum = int.MaxValue) =>
        int.TryParse(Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        && value >= minimum && value <= maximum ? value : fallback;

    internal ModuleOrigin? SelectedOrigin(KeyValuePair<ModuleOrigin, int>[] origins)
    {
        if (origins.Length > 1 && Get("origin") is { } value)
        {
            foreach (var (origin, _) in origins)
                if (string.Equals(origin.ToString(), value, StringComparison.OrdinalIgnoreCase))
                    return origin;
        }

        return null;
    }

    internal string With(params (string Key, object? Value)[] updates) =>
        _navigation.GetUriWithQueryParameters(_location.AbsoluteUri, Values(updates));

    internal void Replace(params (string Key, object? Value)[] updates) =>
        _navigation.NavigateTo(_navigation.GetUriWithQueryParameters(_navigation.Uri, Values(updates)), replace: true);

    internal static string Anchor(string uri, string elementId) => new UriBuilder(uri) { Fragment = elementId }.Uri.AbsoluteUri;

    internal string To(ModuleSystemWorkbenchSection section, params (string Key, object? Value)[] values)
    {
        var path = section == ModuleSystemWorkbenchSection.Overview ? Root : $"{Root}/{section.ToRouteSegment()}";
        return _navigation.GetUriWithQueryParameters(_navigation.ToAbsoluteUri(path).AbsoluteUri, Values(values));
    }

    internal string Inspect(string moduleId, string? tab = null) =>
        With(("module", moduleId), ("tab", tab == "summary" ? null : tab), ("optionQ", null));

    private static Dictionary<string, object?> Values(IEnumerable<(string Key, object? Value)> entries) =>
        entries.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
}
