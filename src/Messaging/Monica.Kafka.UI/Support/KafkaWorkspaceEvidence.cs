using System.Globalization;
using Microsoft.Extensions.Localization;
using Monica.EventBus.Kafka.Models;
using Monica.Kafka.UI.State;
using Monica.UI.Shared.Components.Visual;

namespace Monica.Kafka.UI.Support;

internal static class KafkaWorkspaceEvidence
{
    public static string FormatCount(long? value, IStringLocalizer localizer) =>
        value?.ToString("N0", CultureInfo.CurrentCulture) ?? localizer["Replica:Unavailable"];

    public static string FormatRate(double? value, IStringLocalizer localizer) =>
        value?.ToString("N1", CultureInfo.CurrentCulture) ?? localizer["Replica:Unavailable"];

    public static string ClusterStatus(KafkaClusterSummary? cluster) => cluster switch
    {
        null => "none",
        { Config.HasDirectKafkaAccess: false } => "unavailable",
        { IsReachable: true } => "reachable",
        { ErrorMessage: not null } => "failed",
        _ => "untested"
    };

    public static MoVisualRole ClusterRole(string status) => status switch
    {
        "reachable" => MoVisualRole.Success,
        "failed" => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    public static string OwnerKey(KafkaClusterOwnership ownership) => ownership switch
    {
        KafkaClusterOwnership.RuntimeOwned => "runtime",
        KafkaClusterOwnership.ModuleConfig => "configured",
        _ => "console"
    };

    public static MoVisualRole OwnershipRole(KafkaClusterOwnership ownership) => ownership switch
    {
        KafkaClusterOwnership.ModuleConfig => MoVisualRole.Info,
        KafkaClusterOwnership.Managed => MoVisualRole.Third,
        _ => MoVisualRole.Neutral
    };

    public static string StateKey(string state) => state.ToUpperInvariant() switch
    {
        "STABLE" => "stable",
        "PREPARINGREBALANCE" => "preparing",
        "COMPLETINGREBALANCE" => "completing",
        "EMPTY" => "empty",
        "DEAD" => "dead",
        _ => "unknown"
    };

    public static MoVisualRole GroupRole(string state) => state switch
    {
        "stable" => MoVisualRole.Success,
        "preparing" or "completing" => MoVisualRole.Warning,
        "dead" => MoVisualRole.Error,
        "empty" => MoVisualRole.Neutral,
        _ => MoVisualRole.Info
    };

    public static MoVisualRole LagRole(long? lag) => lag switch
    {
        0 => MoVisualRole.Success,
        > 0 => MoVisualRole.Warning,
        _ => MoVisualRole.Neutral
    };

    public static bool IsSkewed(KafkaTopicSummary topic) => topic is
        { Partitions: > 1, RetainedMessageCount: > 0, LargestRetainedPartition: { } largest }
        && largest.RetainedMessageCount > 1.25 * topic.RetainedMessageCount.Value / topic.Partitions;

    public static string RetentionBucket(long? ms) => ms switch
    {
        null => "default",
        < 0 => "long",
        <= 86_400_000 => "short",
        <= 604_800_000 => "standard",
        _ => "long"
    };

    public static string Retention(long? ms, IStringLocalizer localizer) => ms switch
    {
        null => localizer["Replica:BrokerDefault"],
        < 0 => localizer["Replica:Unlimited"],
        >= 86_400_000 => localizer["Replica:Days", (ms.Value / 86_400_000d).ToString("0.#", CultureInfo.CurrentCulture)],
        >= 3_600_000 => localizer["Replica:Hours", (ms.Value / 3_600_000d).ToString("0.#", CultureInfo.CurrentCulture)],
        >= 60_000 => localizer["Replica:Minutes", (ms.Value / 60_000d).ToString("0.#", CultureInfo.CurrentCulture)],
        _ => localizer["Replica:Milliseconds", ms.Value.ToString("N0", CultureInfo.CurrentCulture)]
    };

    public static string Proportion(double? value, double maximum) =>
        (maximum > 0 ? Math.Clamp((value ?? 0) / maximum * 100, 0, 100) : 0).ToString("0.##", CultureInfo.InvariantCulture) + "%";

    public static KafkaHostSources ClusterSources(KafkaPageState state, KafkaClusterSummary cluster) =>
        Sources(state.Integration.Bindings.Where(binding => binding.ClusterId == cluster.Config.ClusterId), cluster.HasEventBus);

    public static KafkaHostSources GroupSources(KafkaPageState state, string groupId, string? topic = null) =>
        Sources(state.Integration.Bindings.Where(binding => state.SelectedClusterId is { } clusterId &&
            binding.ClusterId == clusterId && binding.GroupId == groupId && (topic is null || binding.Topic == topic)));

    private static KafkaHostSources Sources(IEnumerable<KafkaHostBinding> bindings, bool hasEventBus = false)
    {
        var local = bindings.ToArray();
        return new(hasEventBus || local.Any(binding => binding.ChannelId is null),
            local.Select(binding => binding.ChannelId).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
    }

    public static IReadOnlyList<KafkaGroupEvidence> Groups(KafkaPageState state)
    {
        var rows = (state.LatestPerformance?.ConsumerGroupMetrics ?? []).ToLookup(row => row.GroupId, StringComparer.Ordinal);
        var origins = state.Integration.Bindings.Where(binding => state.SelectedClusterId is { } clusterId &&
            binding.ClusterId == clusterId && binding.GroupId is not null).ToLookup(binding => binding.GroupId, StringComparer.Ordinal);
        return state.ConsumerGroups.Select(group =>
        {
            var metrics = rows[group.GroupId].ToArray();
            var hasError = !string.IsNullOrWhiteSpace(group.ErrorMessage);
            var lag = hasError ? null : metrics.Length > 0
                ? metrics.All(metric => metric.TotalLag.HasValue) ? metrics.Sum(metric => metric.TotalLag.GetValueOrDefault()) : (long?)null
                : group.TotalLag;
            var members = metrics.SelectMany(metric => metric.Members);
            var unassigned = members.Where(member => string.IsNullOrWhiteSpace(member.ConsumerId)).Sum(member => member.Partitions.Count);
            int? partitions = metrics.Length == 0 ? null : members.Sum(member => member.Partitions.Count);
            return new KafkaGroupEvidence(group, StateKey(group.State), lag, unassigned, partitions, metrics, hasError, Sources(origins[group.GroupId]));
        }).ToArray();
    }
}

internal sealed record KafkaHostSources(bool HasEventBus, IReadOnlyList<string> ChannelIds)
{
    public bool HasDataChannel => ChannelIds.Count != 0;
    public bool IsLocal => HasEventBus || HasDataChannel;
}

internal sealed record KafkaGroupEvidence(KafkaConsumerGroupSummary Record, string State, long? Lag, int Unassigned, int? Partitions,
    IReadOnlyList<KafkaConsumerGroupTopicMetrics> Metrics, bool HasError, KafkaHostSources Sources)
{
    public bool HasOffsetGap { get; } = Metrics.Any(metric =>
        metric.Members.Any(member => member.Partitions.Any(partition => partition.OffsetGap > 0)));
    public bool Attention => HasError || HasOffsetGap || State is "dead" or "preparing" or "completing" || (State == "empty" && Lag > 0);
    public string LagTier => Lag switch { null => "error", >= 1000 => "high", > 0 => "low", _ => "zero" };
}

/// <summary>One counted choice in a Kafka evidence distribution.</summary>
/// <param name="Key">Portable URL filter value.</param>
/// <param name="Label">Localized option text.</param>
/// <param name="Count">Records observed in this category.</param>
/// <param name="Role">Semantic color for the category.</param>
/// <param name="Unobserved">Whether the category represents missing measurements.</param>
/// <param name="Readout">Optional localized evidence announced when the option receives keyboard focus.</param>
public sealed record KafkaFacetItem(string Key, string Label, int Count, MoVisualRole Role, bool Unobserved = false, string? Readout = null);
