using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Monica.DataChannel.UI.Pages;

namespace Monica.DataChannel.UI.Support;

/// <summary>The shareable DataChannel workbench selection and filters.</summary>
public sealed record DataChannelQuery
{
    /// <summary>Selected map route within the filtered directory, independent of the exact channel filter.</summary>
    public string? Path { get; init; }
    /// <summary>Exception timeline selection, identified by channel and event sequence.</summary>
    public string? Cursor { get; init; }
    /// <summary>Recent exception window in minutes, or zero for the full retained history.</summary>
    public int Minutes { get; init; }
    /// <summary>Show retention capacities instead of the exception timeline.</summary>
    public bool Compare { get; init; }
    public string? Channel { get; init; }
    /// <summary>Matches a pipeline by its outer transport name in the directory.</summary>
    public string? Transport { get; init; }
    public string? Setup { get; init; }
    public string? Group { get; init; }
    public string? State { get; init; }
    public string? Evidence { get; init; }
    public string? Search { get; init; }
    public string? Sort { get; init; }
    public bool Flat { get; init; }
    public bool AllLanes { get; init; }
    public string? Inspect { get; init; }
    /// <summary>Registration frozen when the inspector opened. Stale links must not silently select a replacement.</summary>
    public string? Registration { get; init; }
    public string? Tab { get; init; }
    public string? Component { get; init; }
    public long? Sequence { get; init; }
    /// <summary>Whether the inspector should open the message debugger.</summary>
    public bool Debugger { get; init; }
    /// <summary>The stable capture slot or legacy registration key selected in the debugger.</summary>
    public string? DebuggerKey { get; init; }

    internal string? CaptureKey => DebuggerKey ?? Component;
    public bool AllRetained { get; init; }
    public string? RecordSearch { get; init; }
    public bool Stack { get; init; }

    public static DataChannelQuery Read(Uri uri)
    {
        var values = QueryHelpers.ParseQuery(uri.Query);
        string? Get(string key) => values.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value[0])
            ? value[0] : null;
        string? Filter(string key) => Get(key) is "all" or "All" ? null : Get(key);

        var debugger = Get("debugger");

        return new()
        {
            Path = Get("path"),
            Cursor = Get("cursor"),
            Minutes = Get("minutes") switch { "5" => 5, "30" => 30, _ => 0 },
            Compare = Get("panel") == "pool",
            Channel = Get("channel"),
            Transport = Filter("transport"),
            Setup = Filter("setup"),
            Group = Filter("group"),
            State = Filter("state"),
            Evidence = Filter("evidence"),
            Search = Get("q"),
            Sort = Get("sort"),
            Flat = Get("view") == "flat",
            AllLanes = Get("horizon") == "all",
            Inspect = Get("inspect"),
            Registration = Get("registration"),
            Tab = Get("tab") is "pipeline" or "endpoints" or "middleware" or "exceptions" ? Get("tab") : null,
            Component = Get("component"),
            Sequence = long.TryParse(Get("seq"), NumberStyles.None, CultureInfo.InvariantCulture, out var sequence) && sequence > 0 ? sequence : null,
            Debugger = debugger is not null,
            DebuggerKey = debugger is "1" ? null : debugger,
            AllRetained = Get("allRetained") == "1",
            RecordSearch = Get("recordQ"),
            Stack = Get("detail") == "stack"
        };
    }

    public string Url(bool exceptions)
    {
        var values = new Dictionary<string, string?>
        {
            ["path"] = exceptions ? null : Path,
            ["cursor"] = exceptions ? Cursor : null,
            ["minutes"] = exceptions && Minutes > 0 ? Minutes.ToString(CultureInfo.InvariantCulture) : null,
            ["panel"] = exceptions && Compare ? "pool" : null,
            ["channel"] = Channel,
            ["transport"] = exceptions ? null : Transport,
            ["setup"] = exceptions ? null : Setup,
            ["group"] = exceptions ? null : Group,
            ["state"] = exceptions ? null : State,
            ["evidence"] = Evidence,
            ["q"] = Search,
            ["sort"] = Sort,
            ["view"] = !exceptions && Flat ? "flat" : null,
            ["horizon"] = exceptions && AllLanes ? "all" : null,
            ["inspect"] = Inspect
        };
        if (Inspect is not null)
        {
            values["registration"] = Registration;
            values["tab"] = Tab;
            values["component"] = Component;
            values["seq"] = Sequence?.ToString(CultureInfo.InvariantCulture);
            values["debugger"] = Debugger ? DebuggerKey ?? "1" : null;
            values["allRetained"] = AllRetained ? "1" : null;
            values["recordQ"] = RecordSearch;
            values["detail"] = Stack ? "stack" : null;
        }

        var route = exceptions ? DataChannelExceptionsPage.PAGE_URL : DataChannelPage.PAGE_URL;
        return QueryHelpers.AddQueryString(route.TrimStart('/'), values);
    }

    public DataChannelQuery Open(ChannelEvidence channel, string? tab = null, string? component = null, bool debugger = false) =>
        Close() with { Inspect = channel.Id, Registration = channel.RegistrationId, Tab = tab, Component = component, Debugger = debugger, DebuggerKey = debugger ? component : null };

    public DataChannelQuery Close() => this with
    {
        Inspect = null, Registration = null, Tab = null, Component = null, Sequence = null, Debugger = false, DebuggerKey = null,
        AllRetained = false, RecordSearch = null, Stack = false
    };
}
