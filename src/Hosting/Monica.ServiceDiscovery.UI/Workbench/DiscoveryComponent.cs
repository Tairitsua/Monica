using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.Core.ApplicationRoles;
using Monica.ServiceDiscovery.UI.Localization;
using Monica.ServiceDiscovery.Models;
using Monica.ServiceDiscovery.UI.State;
using Monica.UI.Shared.Services;

namespace Monica.ServiceDiscovery.UI.Workbench;

/// <summary>Shared formatting used by the five service discovery diagnostic views.</summary>
public abstract class DiscoveryComponent : ComponentBase
{
    [Inject] protected IStringLocalizer<ServiceDiscoveryUIResource> L { get; set; } = default!;
    [Inject] protected MoTimeFormatter UiTime { get; set; } = default!;
    [CascadingParameter] private DiscoveryContext Context { get; set; } = default!;
    private protected DiscoveryWorkbench Workbench => Context.Owner;

    private protected string T(string key, params object[] values)
    {
        var separator = key.IndexOf(':');
        if (separator < 0)
            return values.Length == 0 ? L[$"Discovery:{key}"].Value : L[$"Discovery:{key}", values].Value;
        var group = key[..separator];
        var name = key[(separator + 1)..].Replace("-", string.Empty, StringComparison.Ordinal);
        return values.Length == 0 ? L[$"Discovery:{group}:{name}"].Value : L[$"Discovery:{group}:{name}", values].Value;
    }

    private protected static string Num(double? number) => number?.ToString("0.#", CultureInfo.CurrentCulture) ?? "\u2014";
    private protected static string Pct(double value, double max) =>
        Math.Clamp(value / (max > 0 ? max : 1) * 100, 0, 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";

    private protected static DateTime? KnownTime(DateTime value) => value == default ? null : value;
    private protected static string ShortName(string value) => value[(value.LastIndexOf('.') + 1)..];
    private protected string ReplicaAge(DateTime? time, DateTime reference)
    {
        if (time is null) return "—";
        var delta = reference - time.Value;
        if (delta < TimeSpan.Zero || delta.TotalHours >= 1) return UiTime.Format(time);
        return delta.TotalMinutes < 1 ? T("replica:Ago", delta.Seconds) : T("replica:Elapsed", delta.Minutes, delta.Seconds);
    }

    private protected static string StatusRole(ServiceStatus status) => status switch
    {
        ServiceStatus.Running => "success", ServiceStatus.Error => "error",
        ServiceStatus.Updating => "info", ServiceStatus.Unhealthy => "warning", _ => "neutral"
    };

    private protected static string HeartbeatRole(string health) => health switch
    {
        "Healthy" => "success", "Unhealthy" => "warning", "Offline" => "error", _ => "neutral"
    };

    private protected static string HealthRole(RoleHealthStatus? status) => status switch
    {
        RoleHealthStatus.Healthy => "success", RoleHealthStatus.Degraded => "warning",
        RoleHealthStatus.Unhealthy => "error", RoleHealthStatus.Initializing => "info", _ => "neutral"
    };

    private protected static string RoutingRole(string route) => route switch
    {
        "remote-active-owner" => "primary", "remote-artifact" => "third", "local-active-owner" => "info", _ => "neutral"
    };

    private protected static string EndpointRole(string status) => status switch
    {
        "Resolved" => "success", "Failed" or "Timeout" => "error", "Stale" or "Empty" => "warning", _ => "neutral"
    };

    private protected static string OutcomeRole(string outcome) => outcome switch
    {
        "HttpSuccess" => "success", "HttpFailure" => "warning", "Failure" => "error", "Canceled" => "third", _ => "neutral"
    };

    private protected static string EndpointState(ServiceEndpointDiagnosticsSnapshot snapshot, ServiceEndpointSnapshot target) =>
        target.AttemptedAt is { } at && snapshot.CapturedAt - at > snapshot.Retention ? "Stale" : target.Resolution;

    private protected static bool EndpointAttention(ServiceEndpointDiagnosticsSnapshot snapshot, ServiceEndpointSnapshot target) =>
        EndpointState(snapshot, target) is "Failed" or "Timeout" or "Stale" or "Empty" ||
        target.Calls.Any(IsHttpError);

    private protected static bool IsHttpError(EndpointHttpObservation call) => call.Outcome is "Failure" or "HttpFailure";

    private protected static bool LatestHttpError(ServiceEndpointSnapshot target) =>
        target.Calls.MaxBy(call => call.At) is { } latest && IsHttpError(latest);

    private protected static int EndpointPriority(ServiceEndpointDiagnosticsSnapshot snapshot, ServiceEndpointSnapshot target)
    {
        var resolutionPriority = EndpointState(snapshot, target) switch
        {
            "Failed" or "Timeout" => 100, "Empty" => 80, "Stale" => 40, "Unknown" => 5, _ => 0
        };
        return resolutionPriority + (LatestHttpError(target) ? 60 : 0) + (target.Calls.Any(IsHttpError) ? 25 : 0);
    }

    private protected bool HideListeningAddresses => Context?.Owner.UiSettings?.DisableListeningAddressDisplay == true;

    private protected string? AddressSummary(InstanceState instance) =>
        DiscoveryListeningAddresses.Summary(instance.Metadata, HideListeningAddresses);

    private protected Uri[] ListeningAddresses(ServiceRow service) =>
        HideListeningAddresses ? [] : service.Instances
            .SelectMany(instance => DiscoveryListeningAddresses.Read(instance.State.Metadata))
            .DistinctBy(address => address.AbsoluteUri, StringComparer.Ordinal).ToArray();

    private protected static string ListeningAddressLabel(Uri address)
    {
        var authority = address.GetComponents(UriComponents.SchemeAndServer | UriComponents.StrongPort, UriFormat.UriEscaped);
        return authority + (address.PathAndQuery == "/" ? string.Empty : address.PathAndQuery) + address.Fragment;
    }

    private protected static bool RetainedPrior(ServiceEndpointSnapshot target) =>
        target.Resolution is "Failed" or "Timeout" && target.ResolvedAt is not null && target.Candidates.Count != 0;

    private protected static double? P95(ServiceEndpointSnapshot target)
    {
        if (target.Calls.Count == 0) return null;
        return target.Calls.Select(call => call.DurationMs).Order().ElementAt((int)Math.Ceiling(target.Calls.Count * .95) - 1);
    }

    private protected static string Latency(double? ms) => ms?.ToString("F1", CultureInfo.CurrentCulture) ?? "\u2014";

    private protected static string RiskRole(string risk) => risk == "target-offline" ? "error" : "warning";
    private protected static string CoverageRole(string coverage) => coverage switch
    {
        "single" => "success", "shared" => "third", "unhosted" => "error", _ => "warning"
    };
}
