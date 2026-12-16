using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Monica.Core.Results;
using Monica.UI.Shared.Components.Visual;
using Monica.Utilities.UI.Connectivity.Models;

namespace Monica.Utilities.UI.UIUtilities.Components;

public partial class ConnectivityProbePanel
{
    [Parameter] public string? Stage { get; set; }
    [Parameter] public string? Sheet { get; set; }
    [Parameter] public string? RunId { get; set; }

    private readonly CancellationTokenSource _lifetime = new();
    private Task _probeTask = Task.CompletedTask;
    private long? _errorFocusRevision;
    private ElementReference _errorHeading;
    private bool _disposed;

    protected override void OnInitialized() => State.Changed += OnStateChangedAsync;

    private int? TimeoutInput
    {
        get => State.TimeoutMilliseconds == 0 ? null : State.TimeoutMilliseconds;
        set => State.TimeoutMilliseconds = value ?? 0;
    }

    private string PortPlaceholder => State.ProbeKind switch
    {
        ConnectivityProbeKind.Http => L["Connectivity:DefaultPort", 80],
        ConnectivityProbeKind.Https => L["Connectivity:DefaultPort", 443],
        _ => L["Connectivity:PortRequired"]
    };

    private string PreviewEndpoint(ConnectivityProbeRequest draft)
    {
        try
        {
            return State.Normalize(draft).FormatEndpoint();
        }
        catch (Exception exception) when (exception is ArgumentException or UriFormatException)
        {
            return L[string.IsNullOrWhiteSpace(draft.Host) ? "Connectivity:AwaitTarget" : "Connectivity:InvalidTarget"];
        }
    }

    private string DisplayLabel(ConnectivityProbeView? view) => view is null ? "Connectivity:PlannedProbe"
        : State.IsBusy ? "Connectivity:PreviousCompleted" : "Connectivity:TotalElapsed";

    private string OutcomeLabel(ConnectivityProbeView? view) => L[view?.Result switch
    {
        null when State.IsBusy => "Connectivity:Running",
        null => "Connectivity:Ready",
        { Succeeded: false } => "Connectivity:TransportFailed",
        { ProbeKind: ConnectivityProbeKind.Ping } => "Connectivity:EchoReceived",
        { ProbeKind: ConnectivityProbeKind.Tcp } => "Connectivity:PortReachable",
        _ => "Connectivity:HttpResponseReceived"
    }];

    private string ResultSummary(ConnectivityProbeResult result)
    {
        var unknown = L["Connectivity:Summary:UnknownError"].Value;
        return result.ProbeKind switch
        {
            ConnectivityProbeKind.Ping when result.Succeeded => L["Connectivity:Summary:PingSucceeded", result.Host,
                result.Ping?.ReplyAddress ?? result.Host, result.Ping?.LatencyMilliseconds ?? result.TotalDurationMilliseconds],
            ConnectivityProbeKind.Ping => L["Connectivity:Summary:PingFailed", result.Host,
                result.ResolutionError ?? result.Ping?.FailureMessage ?? unknown],
            ConnectivityProbeKind.Tcp when result.Succeeded => L["Connectivity:Summary:TcpSucceeded", result.Endpoint,
                result.Tcp?.LatencyMilliseconds ?? result.TotalDurationMilliseconds],
            ConnectivityProbeKind.Tcp => L["Connectivity:Summary:TcpFailed", result.Endpoint,
                result.Tcp?.FailureMessage ?? result.ResolutionError ?? unknown],
            _ when result.Succeeded => L["Connectivity:Summary:HttpSucceeded", result.Endpoint,
                ConnectivityProbeView.StatusText(result.Http), result.Http?.LatencyMilliseconds ?? result.TotalDurationMilliseconds],
            _ => L["Connectivity:Summary:HttpFailed", result.Endpoint,
                result.Tcp?.FailureMessage ?? result.Http?.FailureMessage ?? result.ResolutionError ?? unknown]
        };
    }

    private RenderFragment Finding(ConnectivityProbeView view)
    {
        var result = view.Result;
        var origin = Strong(ApplicationIdentity.ResolveAppId());
        var target = Code(result.Endpoint);
        var resolved = view.IsIpLiteral ? Text(L["Pipeline:IpLiteral"])
            : Mark(MoVisualRole.Info, L["Finding:Addresses", result.ResolvedAddresses.Count]);
        var tcpTime = ConnectivityProbeView.Milliseconds(L, result.Tcp?.LatencyMilliseconds);
        var httpTime = ConnectivityProbeView.Milliseconds(L, result.Http?.LatencyMilliseconds);
        var contact = Mark(ConnectivityProbeView.HttpRole(view.StatusCode), $"HTTP {ConnectivityProbeView.StatusText(result.Http)}");
        var budget = Text(ConnectivityProbeView.Milliseconds(L, result.TimeoutMilliseconds));
        var error = L["Connectivity:Summary:UnknownError"].Value;

        return result.ProbeKind switch
        {
            ConnectivityProbeKind.Ping when result.Succeeded => Compose("Finding:PingSucceeded", origin, target, resolved,
                Code(result.Ping?.ReplyAddress ?? result.Host), Mark(MoVisualRole.Success, ConnectivityProbeView.Milliseconds(L, result.Ping?.LatencyMilliseconds)), budget),
            ConnectivityProbeKind.Ping => Compose("Finding:PingFailed", origin, target,
                Mark(MoVisualRole.Error, result.ResolutionError ?? result.Ping?.FailureMessage ?? error),
                Mark(MoVisualRole.Neutral, L["Connectivity:NotAvailable"])),
            ConnectivityProbeKind.Tcp when result.Succeeded => Compose("Finding:TcpSucceeded", origin, target,
                Mark(MoVisualRole.Success, tcpTime), Code(result.Tcp?.RemoteEndpoint ?? "—"), Mark(MoVisualRole.Info, result.Port?.ToString() ?? "—")),
            ConnectivityProbeKind.Tcp => Compose("Finding:TcpFailed", origin, target,
                Mark(MoVisualRole.Warning, tcpTime), budget, Text(result.Tcp?.FailureMessage ?? error)),
            _ when view.HasApplicationError => Compose("Finding:HttpErrorStatus", origin, target, Mark(MoVisualRole.Success, tcpTime), contact, Text(httpTime)),
            _ when result.Succeeded => Compose("Finding:HttpContact", Text(ProtocolTag(result.ProbeKind)), origin, target, resolved,
                Mark(MoVisualRole.Success, tcpTime), contact, Text(httpTime),
                Text(view.IsRedirect ? L["Finding:WithoutRedirect"] : string.Empty),
                view.CertificateBypassed ? Mark(MoVisualRole.Warning, L["Connectivity:CertificateBypassed"]) : Text(string.Empty)),
            _ when view.HttpSkipped => Compose("Finding:HttpSkipped", origin, target, Mark(MoVisualRole.Error, L["Connectivity:TcpTitle"]),
                Mark(MoVisualRole.Warning, tcpTime), budget, Mark(MoVisualRole.Neutral, L["Finding:MethodSkipped", ProtocolTag(result.ProbeKind)])),
            _ when result.Http?.CertificateValidationFailed == true => Compose("Finding:TlsFailed", Mark(MoVisualRole.Success, tcpTime),
                Mark(MoVisualRole.Error, L["Finding:CertificateRejected"]), Text(httpTime)),
            _ => Compose("Finding:HttpFailed", Mark(MoVisualRole.Success, tcpTime),
                Mark(MoVisualRole.Error, L["Finding:MethodFailed", ProtocolTag(result.ProbeKind)]), Text(result.Http?.FailureMessage ?? error))
        };
    }

    private RenderFragment Compose(string key, params RenderFragment[] slots) => MoRichFinding.Compose(L[key], slots);
    private static RenderFragment Text(string text) => builder => builder.AddContent(0, text);
    private static RenderFragment Code(string text) => Inline("span", text, "mo-vl-mono");
    private static RenderFragment Strong(string text) => Inline("strong", text);
    private static RenderFragment Inline(string element, string text, string? css = null) => builder =>
    {
        builder.OpenElement(0, element);
        if (css is not null) builder.AddAttribute(1, "class", css);
        builder.AddContent(2, text);
        builder.CloseElement();
    };

    private static RenderFragment Mark(MoVisualRole role, string value) => builder =>
    {
        builder.OpenComponent<MoValueMark>(0);
        builder.AddAttribute(1, nameof(MoValueMark.Role), role);
        builder.AddAttribute(2, nameof(MoValueMark.ChildContent), Text(value));
        builder.CloseComponent();
    };

    internal static string ProtocolTag(ConnectivityProbeKind kind) => kind.ToString().ToUpperInvariant();
    internal static string Pressed(bool value) => value ? "true" : "false";

    private Task OnStateChangedAsync() => _disposed ? Task.CompletedTask : InvokeAsync(() =>
    {
        if (!_disposed) StateHasChanged();
    });

    private Task RunProbeAsync()
    {
        if (_disposed || State.IsBusy || !_probeTask.IsCompleted) return Task.CompletedTask;
        _errorFocusRevision = null;
        _probeTask = RunOwnedAsync();
        return _probeTask;
    }

    private async Task RunOwnedAsync()
    {
        try
        {
            var operation = State.RunAsync(_lifetime.Token);
            var revision = State.Revision;
            var result = await operation;
            if (_disposed || revision != State.Revision) return;
            if (result.IsFailure()) _errorFocusRevision = revision;
            else SelectStage(null);
        }
        catch (OperationCanceledException exception) when (_disposed || exception.CancellationToken.IsCancellationRequested)
        {
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_disposed || _errorFocusRevision != State.Revision) return;
        _errorFocusRevision = null;
        try { await _errorHeading.FocusAsync(); }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) when (_disposed) { }
    }

    private void Reset()
    {
        _errorFocusRevision = null;
        State.Reset();
        SelectStage(null);
    }

    private void SelectStage(string? stage) =>
        Navigate(Navigation.GetUriWithQueryParameter("stage", stage), replace: true);
    private void ShowSheet(string tab) => SetSheet(tab, null, replace: false);
    private void ReplaceSheet(string tab) => SetSheet(tab, RunId, replace: true);
    private void CloseSheet() => SetSheet(null, null, replace: true);
    private void InspectFromPage(string id) => SetSheet("evidence", id, replace: false);
    private void InspectFromSheet(string id) => SetSheet("evidence", id, replace: true);
    private void InspectLatest() => SetSheet("evidence", null, replace: true);

    private void SetSheet(string? tab, string? runId, bool replace) =>
        Navigate(Navigation.GetUriWithQueryParameters(new Dictionary<string, object?> {
            ["sheet"] = tab, ["run"] = runId
        }), replace: replace);

    private void Navigate(string uri, bool replace)
    {
        if (uri != Navigation.Uri) Navigation.NavigateTo(uri, replace: replace);
    }

    private void LoadFromSheet(ConnectivityProbeRequest request)
    {
        State.LoadDraft(request);
        CloseSheet();
    }

    private void LoadEscalation(ConnectivityProbeRequest request) => State.LoadDraft(request);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        State.Changed -= OnStateChangedAsync;
        await _lifetime.CancelAsync();
        try { await _probeTask; }
        finally { _lifetime.Dispose(); }
    }
}
