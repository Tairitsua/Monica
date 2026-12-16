using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Localization;
using Monica.Kafka.UI.Localization;
using Monica.EventBus.Kafka.Models;
using Monica.Kafka.UI.UIEventBusKafka.State;

namespace Monica.Kafka.UI.UIEventBusKafka.Support;

/// <summary>Shared text and URL state of a Kafka workbench view.</summary>
public abstract class KafkaWorkspaceView : ComponentBase
{
    /// <summary>Gets or sets the evidence owned by the current routed session.</summary>
    [Parameter, EditorRequired] public EventBusKafkaPageState State { get; set; } = null!;

    [Inject] protected NavigationManager Navigation { get; set; } = null!;
    [Inject] protected IStringLocalizer<EventBusKafkaResource> L { get; set; } = null!;

    internal string Q(string key) => KafkaWorkbenchQuery.Get(Navigation, key) ?? "";
    internal void Set(string key, string? value) => KafkaWorkbenchQuery.Set(Navigation, (key, value));
    internal void Toggle(string key, string choice) => Set(key, Q(key) == choice ? null : choice);
    internal void Clear(params string[] keys) => KafkaWorkbenchQuery.Set(Navigation, keys.Select(key => (key, (string?)null)).ToArray());

    internal string Inspect(string kind, string name, string? tab = null, string? topic = null) =>
        KafkaWorkbenchQuery.Inspect(Navigation, State.SelectedClusterId, kind, name, tab, topic);

    internal string Number(long? value) => KafkaWorkspaceEvidence.FormatCount(value, L);
    internal string Rate(double? value) => KafkaWorkspaceEvidence.FormatRate(value, L);
    internal static bool Match(string query, params string[] values) =>
        values.Any(value => value.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase));
}

internal static class KafkaWorkbenchQuery
{
    public const string DATA_CHANNEL_ROUTE = "/datachannel-manage";
    public const string EVENT_BUS_ROUTE = "/event-bus-monitor/subscriptions";

    public static string DataChannels(string? channel = null) => channel is null
        ? QueryHelpers.AddQueryString(DATA_CHANNEL_ROUTE.TrimStart('/'), "transport", "Kafka")
        : QueryHelpers.AddQueryString(DATA_CHANNEL_ROUTE.TrimStart('/'), new Dictionary<string, string?> { ["inspect"] = channel, ["tab"] = "endpoints" });

    public static string? Get(NavigationManager navigation, string key) =>
        QueryHelpers.ParseQuery(new Uri(navigation.Uri).Query).TryGetValue(key, out var value) ? value.ToString() : null;

    public static string With(NavigationManager navigation, params (string Key, string? Value)[] changes) =>
        navigation.GetUriWithQueryParameters(changes.ToDictionary(
            pair => pair.Key, pair => (object?)(string.IsNullOrWhiteSpace(pair.Value) ? null : pair.Value)));

    public static void Set(NavigationManager navigation, params (string Key, string? Value)[] changes) =>
        navigation.NavigateTo(With(navigation, changes), replace: true);

    public static string Inspect(NavigationManager navigation, string? clusterId, string kind, string name, string? tab = null, string? topic = null) =>
        With(navigation, ("cluster", kind == "cluster" ? Get(navigation, "cluster") : clusterId), ("inspect", $"{kind}:{name}"), ("tab", tab), ("topic", topic), ("group", null));
}
