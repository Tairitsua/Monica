using Monica.UI.Hosting;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;
using ModelContextProtocol.Client;
using Monica.AI.AgentCapabilities.Models;
using Monica.AI.Facades;
using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Models;
using Monica.AI.UI.Localization;
using Monica.AI.UI.Shared.Support;
using Monica.AI.UI.UIAgentCapabilities.State;
using Monica.AI.UI.UIMcp.Components;
using Monica.UI.Icons;
using static Monica.AI.UI.UIAgentCapabilities.State.AgentCapabilityPresentation;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.AI.UI.Pages;

/// <summary>Inspects and configures the host's registered skill and MCP catalogs.</summary>
public partial class AgentCapabilityManagePage : IAsyncDisposable
{
    /// <summary>The routed destination for skill administration.</summary>
    public const string PAGE_URL = "/ai/capabilities";

    /// <summary>
    /// Gets or sets the catalog shown by this page. The default is skills.
    /// The value is captured before the initial load; route owners create a new page
    /// for each catalog so its work is canceled and drained when that route retires.
    /// </summary>
    [Parameter] public AgentCapabilityKind CatalogKind { get; set; } = AgentCapabilityKind.Skill;

    [Inject] private AgentCapabilityFacade CapabilityFacade { get; set; } = null!;
    [Inject] private McpFacade McpFacade { get; set; } = null!;
    [Inject] private MoDialogs Dialogs { get; set; } = null!;
    [Inject] private MoNotifications Notices { get; set; } = null!;
    [Inject] private IStringLocalizer<AIResource> L { get; set; } = null!;
    [Inject] private IJSRuntime JSRuntime { get; set; } = null!;
    [Inject] private NavigationManager NavigationManager { get; set; } = null!;

    [Inject] private AIWorkspaceProbeJournal Observations { get; set; } = null!;
    [SupplyParameterFromQuery(Name = "q")] private string? Query { get; set; }
    [SupplyParameterFromQuery(Name = "source")] private string? Source { get; set; }
    [SupplyParameterFromQuery(Name = "avail")] private string? Availability { get; set; }
    [SupplyParameterFromQuery(Name = "inspect")] private string? Inspect { get; set; }
    [SupplyParameterFromQuery(Name = "tab")] private string? Tab { get; set; }

    private readonly OperationLifetime _ui = new();
    private AgentCapabilityAdministrationState _state = null!;
    private AIAdministrationDialogSession _dialogs = null!;
    private bool? _sourcesExpanded;
    private bool _clipboardBusy;

    private bool IsSkill => CatalogKind == AgentCapabilityKind.Skill;
    private bool Busy => _state.IsBusy;
    private string ActiveRoute => IsSkill ? PAGE_URL : McpCapabilityManagePage.PAGE_URL;
    private string PageTitleText => L[IsSkill ? "Administration:Skills" : "Administration:Mcp"];
    private string PageSubtitleText => L[IsSkill ? "Workspace:SkillScope" : "Workspace:McpScope"];
    private bool HasFilters => !string.IsNullOrWhiteSpace(Query) || Source is not null || Availability is not null;
    private int InspectorTab => Tab switch { "tools" => 1, "resources" when Inspected?.Kind == AgentCapabilityKind.Skill => 2, _ => 0 };
    private IReadOnlyList<AgentCapabilityEntryInfo> Entries => IsSkill ? _state.Management?.Skills ?? [] : _state.Management?.McpEntries ?? [];
    private AgentCapabilityEntryInfo? Inspected => _state.Management?.Entries.FirstOrDefault(entry => Same(entry.Key, Inspect));
    private IReadOnlyList<AgentCapabilityEntryInfo> VisibleEntries => Entries.Where(entry =>
        (string.IsNullOrWhiteSpace(Query) || Matches(entry.Name) || Matches(entry.Title) || Matches(entry.Description)
            || Matches(entry.SourcePath) || Matches(entry.McpExternalProfile?.Endpoint) || entry.Tools.Any(tool => Matches(tool.Name)))
        && (Availability is null || !IsSkill || Standing(entry) == Availability)
        && (Source is null || string.Equals(Source, IsSkill ? entry.SourceKind?.ToString() : entry.McpSourceKind?.ToString(), StringComparison.OrdinalIgnoreCase))).ToArray();

    protected override Task OnInitializedAsync()
    {
        _state = new(CapabilityFacade, McpFacade, L, Observations, CatalogKind);
        _dialogs = new(Dialogs);
        return _state.LoadAsync();
    }

    private Task ReloadAsync() => _state.ReloadAsync();
    private void OnSearch(ChangeEventArgs args) => NavigationManager.NavigateTo(Route(("q", Normalize(args.Value))), replace: true);
    private void DismissInspection() => NavigationManager.NavigateTo(Route(("inspect", null), ("tab", null)), replace: true);
    private void SetInspectorTab(int tab) => NavigationManager.NavigateTo(Route(("tab", tab switch
    {
        1 => "tools",
        2 => Inspected?.Kind == AgentCapabilityKind.Skill ? "resources" : "connection",
        _ => null
    })), replace: true);
    private void InspectRelated(string key) => NavigationManager.NavigateTo(Route(("inspect", key), ("tab", null)));
    private string InspectHref(AgentCapabilityEntryInfo entry, string? tab = null) => Route(("inspect", entry.Key), ("tab", tab));
    private string Route(params (string Key, object? Value)[] values) => NavigationManager.GetUriWithQueryParameters(values.ToDictionary(item => item.Key, item => item.Value));
    internal static string CapabilityLink(AgentCapabilityEntryInfo entry) => (entry.Kind == AgentCapabilityKind.Skill ? PAGE_URL : McpCapabilityManagePage.PAGE_URL).TrimStart('/')
        + "?inspect=" + Uri.EscapeDataString(entry.Key);

    private AgentCapabilityEntryInfo? Related(AgentCapabilityEntryInfo? entry) => entry?.Kind switch
    {
        AgentCapabilityKind.Skill when entry.SkillMcpServerName is { } server => _state.Management?.McpEntries.FirstOrDefault(item =>
            item.McpSourceKind == McpCatalogSourceKind.SkillServer && Same(item.Name, server)),
        AgentCapabilityKind.Mcp when entry.McpSourceKind == McpCatalogSourceKind.SkillServer => _state.Management?.Skills.FirstOrDefault(item => Same(item.SkillMcpServerName, entry.Name)),
        _ => null
    };

    private bool Matches(string? value) => value?.Contains(Query!, StringComparison.OrdinalIgnoreCase) == true;
    private static string? Normalize(object? value) => string.IsNullOrWhiteSpace(value?.ToString()) ? null : value.ToString()!.Trim();
    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private static string Transport(AgentCapabilityEntryInfo entry) => entry.McpExternalProfile?.TransportMode.ToString() ?? entry.McpTransportKind?.ToString() ?? "—";
    private static int IssueCount(IEnumerable<AgentCapabilityFileSkillSourceStatusInfo> sources) => sources.Sum(source =>
        source.Issues.Count + source.Paths.Sum(path => Math.Max(path.Exists ? 0 : 1, path.Issues.Count)));
    private Task SetCatalogEnabledAsync(bool enabled) => RunMutationAsync(() => _state.SetCatalogEnabledAsync(CatalogKind, enabled));
    private Task SetEntryEnabledAsync(AgentCapabilityEntryInfo entry, bool enabled) => RunMutationAsync(() => _state.SetEntryEnabledAsync(entry, enabled));
    private Task SetSkillMcpServerEnabledAsync(AgentCapabilityEntryInfo entry, bool enabled) => RunMutationAsync(() => _state.SetSkillMcpServerEnabledAsync(entry, enabled));

    private async Task RunMutationAsync(Func<Task<CapabilityMutationOutcome>> mutate)
    {
        if (Busy || _ui.IsRetired) return;
        ShowMutationOutcome(await mutate());
    }

    private void ShowMutationOutcome(CapabilityMutationOutcome outcome)
    {
        if (_ui.IsRetired || !outcome.Persisted) return;
        Notices.Publish(outcome.Warning ?? L["Common:Success"].Value,
            outcome.Warning is null ? MoNoticeKind.Success : MoNoticeKind.Warning);
    }

    private Task ShowAddMcpProfileDialogAsync() => ShowMcpProfileDialogAsync(null);
    private Task ShowEditMcpProfileDialogAsync(AgentCapabilityEntryInfo entry) => entry is { IsUserManaged: true, McpExternalProfile: not null }
        ? ShowMcpProfileDialogAsync(entry) : Task.CompletedTask;

    private async Task ShowMcpProfileDialogAsync(AgentCapabilityEntryInfo? entry)
    {
        if (Busy || _ui.IsRetired) return;
        var capture = _state.CaptureExternalProfile(entry);
        CapabilityMutationOutcome? saveOutcome = null;
        var parameters = new Dictionary<string, object?>
        {
            [nameof(ExternalMcpProfileDialog.Profile)] = capture.Profile,
            [nameof(ExternalMcpProfileDialog.IsEdit)] = entry is not null,
            [nameof(ExternalMcpProfileDialog.SubmitText)] = L["Common:Actions:Save"].Value,
            [nameof(ExternalMcpProfileDialog.OnSave)] = (Func<ExternalMcpClientProfile, CancellationToken, Task<string?>>)(async (profile, token) =>
            {
                var save = _state.SaveExternalProfileAsync(capture, profile, token);
                if (!_ui.IsRetired) await InvokeAsync(StateHasChanged);
                saveOutcome = await save;
                if (!_ui.IsRetired) await InvokeAsync(StateHasChanged);
                return saveOutcome.Error;
            })
        };
        await _dialogs.ShowAsync<ExternalMcpProfileDialog>(
            L[entry is null ? "Capabilities:Mcp:Dialog:AddTitle" : "Capabilities:Mcp:Dialog:EditTitle"], parameters);
        if (saveOutcome is { Persisted: true })
            ShowMutationOutcome(saveOutcome);
    }

    private async Task DeleteMcpProfileAsync(AgentCapabilityEntryInfo entry)
    {
        if (Busy || !entry.IsUserManaged || _ui.IsRetired) return;
        if (await _dialogs.ConfirmAsync(L["Common:Confirm"], L["Capabilities:Mcp:DeleteConfirm", entry.Name], L["Common:Delete"])
            && !_ui.IsRetired) await RunMutationAsync(() => _state.DeleteExternalProfileAsync(entry));
    }

    private async Task TestAndShowAsync(AgentCapabilityEntryInfo entry)
    {
        if (Busy || _ui.IsRetired) return;
        await _state.TestMcpAsync(entry);
        if (_ui.IsRetired || _state.Probe(entry.Key) is not { } probe) return;
        if (probe.Result is { } result) Notices.Publish(Connectivity(L, result), result.Success ? MoNoticeKind.Success : MoNoticeKind.Error);
        NavigationManager.NavigateTo(InspectHref(entry, "connection"), replace: Same(entry.Key, Inspect));
    }

    private static bool CanCopyMcpConfig(AgentCapabilityEntryInfo entry) => entry.Kind == AgentCapabilityKind.Mcp
        && (entry.McpExternalProfile is not null || entry.McpTransportKind == McpServerTransportKind.Http
            && (!string.IsNullOrWhiteSpace(entry.McpDisplayUrl) || !string.IsNullOrWhiteSpace(entry.McpEndpointPath)));
    private static bool CanExportSkillPack(AgentCapabilityEntryInfo entry) => entry.Kind == AgentCapabilityKind.Mcp
        && entry.McpExternalProfile is null && entry.McpTransportKind == McpServerTransportKind.Http
        && !string.IsNullOrWhiteSpace(entry.McpEndpointPath);

    private Task ShowSkillPackExportDialogAsync(AgentCapabilityEntryInfo entry) => !CanExportSkillPack(entry) || Busy || _ui.IsRetired
        ? Task.CompletedTask : _dialogs.ShowAsync<SkillPackExportDialog>(L["Capabilities:Mcp:ExportSkill:Title"], new()
        {
            [nameof(SkillPackExportDialog.ServerName)] = entry.Name,
            [nameof(SkillPackExportDialog.DefaultEndpoint)] = ResolveMcpEndpointUrl(entry),
            [nameof(SkillPackExportDialog.ToolCount)] = entry.Tools.Count
        });

    private string ResolveMcpEndpointUrl(AgentCapabilityEntryInfo entry) => entry.McpExternalProfile?.Endpoint
        ?? (!string.IsNullOrWhiteSpace(entry.McpDisplayUrl) ? entry.McpDisplayUrl
            : new Uri(NavigationManager.BaseUri).GetLeftPart(UriPartial.Authority).TrimEnd('/')
              + "/" + entry.McpEndpointPath!.TrimStart('/'));

    private async Task CopyMcpConfigAsync(AgentCapabilityEntryInfo entry)
    {
        if (Busy || !CanCopyMcpConfig(entry) || _clipboardBusy || _ui.IsRetired) return;
        _clipboardBusy = true;
        try
        {
            await _ui.RunAsync(async token =>
            {
                var endpoint = ResolveMcpEndpointUrl(entry);
                if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    _ui.TryApply(() => Notices.Publish(L["Capabilities:Mcp:CopyConfigFailed"], MoNoticeKind.Error));
                    return;
                }
                if (entry.McpExternalProfile?.Headers.Count > 0 && !await _dialogs.ConfirmAsync(L["Common:Confirm"],
                        L["Capabilities:Administration:CopyHeadersConfirm", entry.Name], L["Capabilities:Administration:CopyIncludingHeaders"])) return;
                token.ThrowIfCancellationRequested();
                var server = new Dictionary<string, object?>
                {
                    ["type"] = entry.McpExternalProfile?.TransportMode == HttpTransportMode.Sse ? "sse" : "http",
                    ["url"] = endpoint
                };
                if (entry.McpExternalProfile?.Headers.Count > 0) server["headers"] = entry.McpExternalProfile.Headers;
                var payload = new Dictionary<string, object?> { ["mcpServers"] = new Dictionary<string, object?> { [entry.Name] = server } };
                var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                var copied = await JSRuntime.InvokeAsync<bool>("MoClipboard.copyText", token, json);
                token.ThrowIfCancellationRequested();
                _ui.TryApply(() => Notices.Publish(L[copied ? "Capabilities:Mcp:CopyConfigSuccess" : "Capabilities:Mcp:CopyConfigFailed"], copied ? MoNoticeKind.Success : MoNoticeKind.Error));
            });
        }
        catch (OperationCanceledException) when (_ui.IsRetired) { }
        catch (Exception) { _ui.TryApply(() => Notices.Publish(L["Capabilities:Mcp:CopyConfigFailed"], MoNoticeKind.Error)); }
        finally { _ui.TryApply(() => _clipboardBusy = false); }
    }

    /// <summary>Cancels and drains component-owned consumers without disposing borrowed services.</summary>
    public async ValueTask DisposeAsync() => await Task.WhenAll(
        _ui.RetireAsync().AsTask(), _dialogs.DisposeAsync().AsTask(), _state.DisposeAsync().AsTask());
}
