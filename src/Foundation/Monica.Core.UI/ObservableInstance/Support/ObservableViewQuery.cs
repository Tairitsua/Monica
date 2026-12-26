using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Monica.Core.ObservableInstance.Models;
using Microsoft.Extensions.Primitives;

namespace Monica.Core.UI.ObservableInstance.Support;

/// <summary>Reads and updates the workbench's shareable route, filters, and evidence selection.</summary>
public sealed class ObservableViewQuery
{
    internal const string MonitorPath = "/observable-instance-monitor";
    internal const string ExceptionsPath = MonitorPath + "/exceptions";
    private readonly NavigationManager _navigation;

    private readonly Dictionary<string, StringValues> _values;
    private readonly bool _exceptionRoute;

    internal ObservableViewQuery(NavigationManager navigation)
    {
        _navigation = navigation;
        _exceptionRoute = navigation.ToBaseRelativePath(navigation.Uri).Split('?', '#')[0].TrimEnd('/').Equals(ExceptionsPath[1..], StringComparison.OrdinalIgnoreCase);
        _values = QueryHelpers.ParseQuery(navigation.ToAbsoluteUri(navigation.Uri).Query);
    }

    internal string? this[string key] => _values.TryGetValue(key, out var values) &&
        !string.IsNullOrWhiteSpace(values[0]) ? values[0] : null;
    internal string Search => this["q"]?.Trim() ?? "";
    // An explicitly supplied registration must match, even if the link is empty or malformed.
    internal string? Registration => _values.TryGetValue("registration", out var values)
        ? values.Count == 1 ? values[0] ?? "" : "" : null;
    internal bool Unassigned => _exceptionRoute && this["scope"] == "unassigned";
    internal string? Role => Unassigned ? null : this["role"];
    internal string? Record => _values.TryGetValue("record", out var record) ? record.ToString() : null;
    internal string? Inspector => this["inspect"];
    internal string Timeline => this["tab"] switch
    {
        "exceptions" => "exceptions",
        "timeline" => "timeline",
        "current" => "current",
        null when _exceptionRoute => "exceptions",
        _ => "current"
    };
    internal long? Sequence => long.TryParse(this["seq"], NumberStyles.None, CultureInfo.InvariantCulture, out var seq) && seq > 0
        ? seq : null;

    internal DateTime? Bound(string name) =>
        long.TryParse(this[name], NumberStyles.Integer, CultureInfo.InvariantCulture, out var unix) &&
        unix is >= -62135596800000 and <= 253402300799999
            ? DateTimeOffset.FromUnixTimeMilliseconds(unix).UtcDateTime : null;

    internal static bool OwnsPath(NavigationManager navigation, string location, bool exceptions)
    {
        var path = "/" + navigation.ToBaseRelativePath(location).Split('?', '#')[0].TrimEnd('/');
        return path.Equals(exceptions ? ExceptionsPath : MonitorPath, StringComparison.OrdinalIgnoreCase);
    }

    internal string Inspect(ObservableInstanceReference identity, string? tab = null, long? sequence = null) =>
        _navigation.GetUriWithQueryParameters(new ObservableInspection(identity, tab, sequence).Parameters());

    internal string Exceptions(string source) => Link(_navigation, ExceptionsPath, ("source", source), ("role", Role));

    internal static string Link(NavigationManager navigation, string path, params (string Key, string? Value)[] values) =>
        QueryHelpers.AddQueryString(navigation.ToAbsoluteUri(path.TrimStart('/')).ToString(),
            values.Where(item => item.Value is not null).Select(item => new KeyValuePair<string, string?>(item.Key, item.Value)));

    internal static string Epoch(DateTime instant) => new DateTimeOffset(instant).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
}

/// <summary>Qualifies a timeline position by the resource that owns its sequence.</summary>
/// <param name="Identity">Both the instance ID and the registration observed in the originating capture.</param>
/// <param name="Tab">Initial evidence view, optionally including a timeline filter.</param>
/// <param name="Sequence">Position within this registration, when known.</param>
public sealed record ObservableInspection(ObservableInstanceReference Identity, string? Tab = null, long? Sequence = null)
{
    internal Dictionary<string, object?> Parameters() => new()
    {
        ["inspect"] = Identity.InstanceId, ["registration"] = Identity.RegistrationId, ["tab"] = Tab, ["seq"] = Sequence
    };
}
