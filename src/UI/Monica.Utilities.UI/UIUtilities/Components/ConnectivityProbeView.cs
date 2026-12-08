using System.Globalization;
using System.Net;
using Microsoft.Extensions.Localization;
using Monica.UI.Icons;
using Monica.UI.Shared.Components.Visual;
using Monica.Utilities.UI.Connectivity.Models;
using Monica.Utilities.UI.Localization;
using Monica.Utilities.UI.UIUtilities.State;

namespace Monica.Utilities.UI.UIUtilities.Components;

internal sealed class ConnectivityProbeView
{
    public ConnectivityProbeView(ConnectivityProbeRun run)
    {
        Run = run;
        var result = run.Result;
        IsIpLiteral = IPAddress.TryParse(result.Host, out _);
        Stages = [new("dns", result.ResolutionError is null && result.ResolvedAddresses.Count != 0,
            result.ResolutionError is null ? MoVisualRole.Info : MoVisualRole.Error, Error: result.ResolutionError)];
        if (result.Ping is { } ping)
            Stages.Add(TransportStage("ping", ping.Succeeded, ping.LatencyMilliseconds, ping.FailureMessage));
        if (result.Tcp is { } tcp)
            Stages.Add(TransportStage("tcp", tcp.Succeeded, tcp.LatencyMilliseconds, tcp.FailureMessage));
        if (result.Http is { } http)
        {
            Stages.Add(new Stage("http", http.Succeeded, HttpSkipped ? MoVisualRole.Neutral
                : http.Succeeded ? HttpStageRole(http.LatencyMilliseconds) : MoVisualRole.Error,
                HttpSkipped ? null : http.LatencyMilliseconds, HttpSkipped, http.FailureMessage));
        }

        var measured = Stages.Where(stage => stage.Latency.HasValue).Select(stage => stage.Latency!.Value).ToArray();
        UnmeasuredOverhead = Math.Max(0, result.TotalDurationMilliseconds - measured.Sum());
        AxisMax = Math.Max(result.TimeoutMilliseconds * 1.12, measured.DefaultIfEmpty(0).Max() * 1.08);
    }

    public ConnectivityProbeRun Run { get; }
    public ConnectivityProbeResult Result => Run.Result;
    public List<Stage> Stages { get; }
    public bool IsIpLiteral { get; }
    public bool HttpSkipped => Result.Http is not null && Result.Tcp is { Succeeded: false };
    public bool CertificateBypassed => Result.ProbeKind == ConnectivityProbeKind.Https && Run.Request.AllowInvalidCertificate;
    public int? StatusCode => (int?)Result.Http?.StatusCode;
    public bool HasApplicationError => StatusCode >= 400;
    public bool IsRedirect => StatusCode is >= 300 and < 400;
    public MoVisualRole Role => !Result.Succeeded ? MoVisualRole.Error
        : HasApplicationError || CertificateBypassed ? MoVisualRole.Warning : MoVisualRole.Success;
    public long UnmeasuredOverhead { get; }
    public double AxisMax { get; }
    public double BudgetPercent => Math.Min(92, Result.TimeoutMilliseconds / AxisMax * 100);
    public Stage DefaultStage => Stages.FirstOrDefault(stage => stage.Role == MoVisualRole.Error) ?? Stages[^1];

    public static MoVisualRole HttpRole(int? statusCode) => statusCode switch
    {
        >= 500 => MoVisualRole.Error,
        >= 400 => MoVisualRole.Warning,
        >= 300 => MoVisualRole.Info,
        not null => MoVisualRole.Success,
        _ => MoVisualRole.Neutral
    };

    public static string KindName(IStringLocalizer<UtilitiesResource> localizer, ConnectivityProbeKind kind) => kind switch
    {
        ConnectivityProbeKind.Ping => localizer["Connectivity:Kinds:Ping"],
        ConnectivityProbeKind.Tcp => localizer["Connectivity:Kinds:Tcp"],
        ConnectivityProbeKind.Http => localizer["Connectivity:Kinds:Http"],
        ConnectivityProbeKind.Https => localizer["Connectivity:Kinds:Https"],
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static string StatusText(ConnectivityHttpProbeResult? http) =>
        http?.StatusCode is { } statusCode ? $"{(int)statusCode} {http.ReasonPhrase}".TrimEnd() : string.Empty;

    public static string StageName(IStringLocalizer<UtilitiesResource> localizer, string id, ConnectivityProbeKind kind, bool ipLiteral) => id switch
    {
        "dns" => localizer[ipLiteral ? "Pipeline:IpLiteral" : "Connectivity:AddressResolution"],
        "ping" => localizer["Connectivity:PingTitle"],
        "tcp" => localizer["Connectivity:TcpTitle"],
        _ => localizer[kind == ConnectivityProbeKind.Https ? "Pipeline:Https" : "Pipeline:Http"]
    };

    public static string StageIcon(string id, ConnectivityProbeKind kind) => id switch
    {
        "dns" => MoIcons.Globe,
        "ping" => MoIcons.Radio,
        "tcp" => MoIcons.Plug,
        _ => kind == ConnectivityProbeKind.Https ? MoIcons.Lock : MoIcons.Send
    };

    public static string Number(long value) => value.ToString("N0", CultureInfo.CurrentCulture);
    public static string Percent(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "%";
    public static string Milliseconds(IStringLocalizer<UtilitiesResource> localizer, long? value) =>
        value is { } measured ? localizer["Connectivity:Milliseconds", measured] : localizer["Connectivity:NotAvailable"];

    private MoVisualRole HttpStageRole(long? latency)
    {
        var role = HttpRole(StatusCode);
        return role == MoVisualRole.Success && latency >= Result.TimeoutMilliseconds * .75 ? MoVisualRole.Warning : role;
    }

    private Stage TransportStage(string id, bool succeeded, long? latency, string? error) =>
        new(id, succeeded, !succeeded ? MoVisualRole.Error
            : latency >= Result.TimeoutMilliseconds * .75 ? MoVisualRole.Warning : MoVisualRole.Success, latency, Error: error);

    internal sealed record Stage(string Id, bool Succeeded, MoVisualRole Role, long? Latency = null, bool Skipped = false, string? Error = null);
}
