using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Monica.BuildingBlocks.Models;

namespace Monica.BuildingBlocks.UI.UIBuildingBlocks.Models;

internal sealed class BuildingBlockQueryState
{
    internal static readonly string[] DisplayFields = ["owner", "role", "tags", "health"];
    internal static readonly string[] Facets = ["tier", "domain", "role", "tag", "owner", "runtime"];
    internal static readonly string[] Filters = ["q", "kinds", "kind", "layer", .. Facets, "dim", "gap", "deps", "alerts", "sort"];
    private static readonly string[] GraphFilters = ["q", "kinds", "layer", .. Facets, "gap", "deps", "alerts", "hideIso", "connected"];
    private static readonly string[] Retained = ["q", "kinds", "layer", .. Facets, "gap", "deps", "alerts", "show"];
    private readonly Dictionary<string, string?> _values;

    private BuildingBlockQueryState(Dictionary<string, string?> values, bool catalog)
    {
        _values = values;
        var kinds = values.GetValueOrDefault("kinds") ?? values.GetValueOrDefault("kind");
        values.Remove("kind");
        if (!string.IsNullOrEmpty(kinds))
            values["kinds"] = kinds;

        AllKinds = string.IsNullOrEmpty(kinds);
        Kinds = (kinds ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(value => Enum.TryParse<BuildingBlockKind>(value, true, out var kind) && Enum.IsDefined(kind)
                ? kind : BuildingBlockKind.None)
            .Where(kind => kind != BuildingBlockKind.None).ToHashSet();

        var show = values.GetValueOrDefault("show");
        Fields = show is null or "" ? new HashSet<string>(catalog ? ["role", "tags", "health"] : ["role", "health"])
            : show.Split(',', StringSplitOptions.TrimEntries).Where(DisplayFields.Contains).ToHashSet(StringComparer.Ordinal);
    }

    internal static BuildingBlockQueryState Read(NavigationManager navigation, bool catalog)
        => new(QueryHelpers.ParseQuery(new Uri(navigation.Uri).Query)
            .ToDictionary(pair => pair.Key, pair => (string?)pair.Value.ToString(), StringComparer.Ordinal), catalog);

    internal bool AllKinds { get; }
    internal HashSet<BuildingBlockKind> Kinds { get; }
    internal HashSet<string> Fields { get; }
    internal bool NoKinds => !AllKinds && Kinds.Count == 0;
    internal bool HasFilters => Filters.Any(key => key != "sort" && this[key].Length != 0);
    internal int ActiveGraphFilterCount => GraphFilters.Count(key => this[key].Length > 0);
    internal string this[string key] => _values.GetValueOrDefault(key) ?? "";
    internal bool IsOn(string key) => this[key] == "1";
    internal bool Shows(string key) => Fields.Contains(key);
    internal bool Includes(BuildingBlockKind kind) => AllKinds || Kinds.Contains(kind);
    internal int Int(string key, int fallback) => int.TryParse(this[key], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        ? value : fallback;

    internal string Link(string path, bool samePage, params (string Key, string? Value)[] changes)
    {
        var values = samePage ? new Dictionary<string, string?>(_values, StringComparer.Ordinal)
            : _values.Where(pair => Retained.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        foreach (var (key, value) in changes)
        {
            if (string.IsNullOrEmpty(value))
                values.Remove(key);
            else
                values[key] = value;
        }

        return QueryHelpers.AddQueryString(path, values);
    }

    internal string ToggleField(string key)
    {
        var next = DisplayFields.Where(field => field == key ? !Shows(field) : Shows(field)).ToArray();
        return next.Length == 0 ? "none" : string.Join(',', next);
    }

    internal static string? EncodeKinds(IReadOnlyCollection<BuildingBlockKind> selected, int total)
        => selected.Count == 0 ? "none" : selected.Count == total ? null : string.Join(',', selected.Order());
}
