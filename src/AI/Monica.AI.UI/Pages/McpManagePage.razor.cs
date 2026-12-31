using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ModelContextProtocol.Client;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Mcp.Models;
using Monica.AI.UI.Shared.Support;
using Monica.AI.UI.AgentCapabilities.State;
using Monica.AI.UI.Mcp.Components;
using static Monica.AI.UI.AgentCapabilities.State.AgentCapabilityPresentation;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.AI.UI.Pages;

/// <summary>Manages MCP services, external clients, connectivity and skill pack export.</summary>
public partial class McpManagePage
{
    private protected override AgentCapabilityKind Kind => AgentCapabilityKind.Mcp;
    [Inject] private MoDialogs Dialogs { get; set; } = null!;
    [Inject] private IJSRuntime JSRuntime { get; set; } = null!;
    [SupplyParameterFromQuery(Name = "view")] private string? View { get; set; }

    private AIAdministrationDialogSession _dialogs = null!;
    private bool _clipboardBusy;

    private bool Map => View != "list";

    /// <inheritdoc />
    protected override void OnInitialized() => _dialogs = new(Dialogs);

    private bool MatchesFilters(McpCapabilityEntry entry) =>
        (MatchesQuery(entry) || Matches(entry.ExternalProfile?.Endpoint))
        && (Availability != "issues" || HasIssue(entry))
        && (Source is null || Same(Source, entry.Origin.ToString()));

    private bool HasIssue(McpCapabilityEntry entry) =>
        State.Probe(entry.Key) is { } probe ? probe.Error is not null || probe.Result is { Success: false } : entry.DiscoveryError is not null;

    private Task ShowAddMcpProfileDialogAsync() => ShowMcpProfileDialogAsync(null);
    private Task ShowEditMcpProfileDialogAsync(McpCapabilityEntry entry) => entry is { IsUserManaged: true, ExternalProfile: not null }
        ? ShowMcpProfileDialogAsync(entry) : Task.CompletedTask;

    private async Task ShowMcpProfileDialogAsync(McpCapabilityEntry? entry)
    {
        if (Busy || Lifetime.IsRetired) return;
        var capture = State.CaptureExternalProfile(entry);
        CapabilityMutationOutcome? saveOutcome = null;
        var parameters = new Dictionary<string, object?>
        {
            [nameof(ExternalMcpProfileDialog.Profile)] = capture.Profile,
            [nameof(ExternalMcpProfileDialog.IsEdit)] = entry is not null,
            [nameof(ExternalMcpProfileDialog.SubmitText)] = L["Common:Actions:Save"].Value,
            [nameof(ExternalMcpProfileDialog.OnSave)] = (Func<ExternalMcpClientProfile, CancellationToken, Task<string?>>)(async (profile, token) =>
            {
                var save = State.SaveExternalProfileAsync(capture, profile, token);
                if (!Lifetime.IsRetired) await InvokeAsync(StateHasChanged);
                saveOutcome = await save;
                if (!Lifetime.IsRetired) await InvokeAsync(StateHasChanged);
                return saveOutcome.Error;
            })
        };
        await _dialogs.ShowAsync<ExternalMcpProfileDialog>(
            L[entry is null ? "Capabilities:Mcp:Dialog:AddTitle" : "Capabilities:Mcp:Dialog:EditTitle"], parameters);
        if (saveOutcome is { Persisted: true })
            ShowMutationOutcome(saveOutcome);
    }

    private async Task DeleteMcpProfileAsync(McpCapabilityEntry entry)
    {
        if (Busy || !entry.IsUserManaged || Lifetime.IsRetired) return;
        if (await _dialogs.ConfirmAsync(L["Common:Confirm"], L["Capabilities:Mcp:DeleteConfirm", entry.Name], L["Common:Delete"])
            && !Lifetime.IsRetired) await RunMutationAsync(() => State.DeleteExternalProfileAsync(entry));
    }

    private async Task TestAndShowAsync(McpCapabilityEntry entry)
    {
        if (Busy || Lifetime.IsRetired) return;
        await State.TestMcpAsync(entry);
        if (Lifetime.IsRetired || State.Probe(entry.Key) is not { } probe) return;
        if (probe.Result is { } result) Notices.Publish(Connectivity(L, result), result.Success ? MoNoticeKind.Success : MoNoticeKind.Error);
        NavigationManager.NavigateTo(InspectHref(entry, "connection"), replace: Same(entry.Key, Inspect));
    }

    private static bool CanCopyMcpConfig(McpCapabilityEntry entry) =>
        entry.ExternalProfile is not null || entry.TransportKind == McpServerTransportKind.Http
        && (!string.IsNullOrWhiteSpace(entry.DisplayUrl) || !string.IsNullOrWhiteSpace(entry.EndpointPath));

    private static bool CanExportSkillPack(McpCapabilityEntry entry) =>
        entry.TransportKind == McpServerTransportKind.Http && !string.IsNullOrWhiteSpace(entry.EndpointPath);

    private Task ShowSkillPackExportDialogAsync(McpCapabilityEntry entry) => !CanExportSkillPack(entry) || Busy || Lifetime.IsRetired
        ? Task.CompletedTask : _dialogs.ShowAsync<SkillPackExportDialog>(L["Capabilities:Mcp:ExportSkill:Title"], new()
        {
            [nameof(SkillPackExportDialog.ServerName)] = entry.Name,
            [nameof(SkillPackExportDialog.DefaultEndpoint)] = ResolveMcpEndpointUrl(entry),
            [nameof(SkillPackExportDialog.ToolCount)] = entry.Tools.Count
        });

    private string ResolveMcpEndpointUrl(McpCapabilityEntry entry) =>
        !string.IsNullOrWhiteSpace(entry.DisplayUrl) ? entry.DisplayUrl
            : new Uri(NavigationManager.BaseUri).GetLeftPart(UriPartial.Authority).TrimEnd('/')
              + "/" + entry.EndpointPath!.TrimStart('/');

    private async Task CopyMcpConfigAsync(McpCapabilityEntry entry)
    {
        if (Busy || !CanCopyMcpConfig(entry) || _clipboardBusy || Lifetime.IsRetired) return;
        _clipboardBusy = true;
        try
        {
            await Lifetime.RunAsync(async token =>
            {
                var endpoint = ResolveMcpEndpointUrl(entry);
                if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    Lifetime.TryApply(() => Notices.Publish(L["Capabilities:Mcp:CopyConfigFailed"], MoNoticeKind.Error));
                    return;
                }
                var server = new Dictionary<string, object?>
                {
                    ["type"] = entry.ExternalProfile?.TransportMode == HttpTransportMode.Sse ? "sse" : "http",
                    ["url"] = endpoint
                };
                var payload = new Dictionary<string, object?> { ["mcpServers"] = new Dictionary<string, object?> { [entry.Name] = server } };
                var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                var copied = await JSRuntime.InvokeAsync<bool>("MoClipboard.copyText", token, json);
                token.ThrowIfCancellationRequested();
                Lifetime.TryApply(() => Notices.Publish(L[copied ? "Capabilities:Mcp:CopyConfigSuccess" : "Capabilities:Mcp:CopyConfigFailed"], copied ? MoNoticeKind.Success : MoNoticeKind.Error));
            });
        }
        catch (OperationCanceledException) when (Lifetime.IsRetired) { }
        catch (Exception) { Lifetime.TryApply(() => Notices.Publish(L["Capabilities:Mcp:CopyConfigFailed"], MoNoticeKind.Error)); }
        finally { Lifetime.TryApply(() => _clipboardBusy = false); }
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync() =>
        await Task.WhenAll(base.DisposeAsync().AsTask(), _dialogs.DisposeAsync().AsTask());
}
