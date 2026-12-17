using Monica.UI.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.AI.UI.Localization;
using Monica.Core.Results;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.AI.UI.Shared.Support;

/// <summary>Owns cancellable capture, dialog retirement and URL evidence for a routed Knowledge &amp; Retrieval visit.</summary>
[StreamRendering]
public abstract class KnowledgeRetrievalPageBase : ComponentBase, IAsyncDisposable
{
    [Inject] private KnowledgeRetrievalState State { get; set; } = null!;
    [Inject] private MoDialogs Dialogs { get; set; } = null!;
    [Inject] private MoNotifications Notices { get; set; } = null!;
    [Inject] private IStringLocalizer<AIResource> Localizer { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;

    /// <summary>Evidence selection encoded as a stable subject key.</summary>
    [SupplyParameterFromQuery(Name = "inspect")] public string? Inspection { get; set; }
    /// <summary>Chunk highlighted on a direct evidence URL.</summary>
    [SupplyParameterFromQuery(Name = "chunk")] public int? InspectionChunk { get; set; }
    /// <summary>Whether the evidence URL opens the raw-source tab.</summary>
    [SupplyParameterFromQuery(Name = "raw")] public string? InspectionRaw { get; set; }

    private readonly OperationLifetime _lifetime = new();
    private AIAdministrationDialogSession _dialogs = null!;
    private Task? _polling;
    private bool _refreshing;
    private protected KnowledgeRetrievalState Workbench => State;
    private protected AIAdministrationDialogSession DialogSession => _dialogs;
    private protected bool IsRetired => _lifetime.IsRetired;
    private protected bool Refreshing => _refreshing;
    private protected NavigationManager Nav => Navigation;
    private protected virtual bool PollQueue => false;

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        _dialogs = new AIAdministrationDialogSession(Dialogs);
        await CaptureAsync(false);
    }

    /// <inheritdoc />
    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && PollQueue && !IsRetired) _polling = ObserveQueueAsync();
        return Task.CompletedTask;
    }

    private protected string K(string key, params object[] args) =>
        args.Length == 0 ? Localizer[$"KnowledgeRetrieval:{key}"].Value : Localizer[$"KnowledgeRetrieval:{key}", args].Value;

    private protected Task RefreshAsync() => CaptureAsync(true);
    private Task CaptureAsync(bool force) => RunAsync(async token =>
    {
        if (_refreshing) return;
        _refreshing = true;
        try { await State.RefreshAsync(force, sample: true, token); }
        finally { _refreshing = false; }
    });

    private async Task ObserveQueueAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token))
            {
                if (!State.HasActiveBatches && !NeedsBatchObservation) continue;
                await InvokeAsync(() => RunAsync(async token =>
                {
                    if (_refreshing) return;
                    var wasActive = State.HasActiveBatches;
                    await State.RefreshAsync(force: true, sample: false, token);
                    if (!State.HasActiveBatches && (wasActive || NeedsBatchObservation))
                    {
                        NeedsBatchObservation = false;
                        await State.RefreshAsync(force: true, sample: true, token);
                    }
                    if (!IsRetired) StateHasChanged();
                }));
            }
        }
        catch (OperationCanceledException) when (IsRetired) { }
    }

    private protected bool NeedsBatchObservation { get; set; }

    private protected async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (IsRetired) return;
        try { await _lifetime.RunAsync(work); }
        catch (OperationCanceledException) when (IsRetired) { }
    }

    private protected void SetQuery(string key, string? value) => SetQuery(new Dictionary<string, object?> { [key] = value });

    private protected void SetQuery(IReadOnlyDictionary<string, object?> changes, bool replace = true)
    {
        var destination = Navigation.GetUriWithQueryParameters(changes);
        if (destination != Navigation.Uri) Navigation.NavigateTo(destination, replace: replace);
    }

    private protected void OpenEvidence(string key, int? chunk = null) => SetQuery(new Dictionary<string, object?>
        { ["inspect"] = key, ["chunk"] = chunk, ["raw"] = null }, replace: false);

    private protected void SetEvidenceReadingMode(bool raw) => SetQuery("raw", raw ? "1"
        : Inspection?.StartsWith("source:", StringComparison.Ordinal) == true ? "0" : null);

    private protected void CloseEvidence() => SetQuery(new Dictionary<string, object?>
        { ["inspect"] = null, ["chunk"] = null, ["raw"] = null });

    private protected void Report(Result outcome)
    {
        if (IsRetired) return;
        if (outcome.IsFailure())
            Notices.Publish(outcome.Message ?? K("failedOperation"), MoNoticeKind.Error);
        else
            Notices.Publish(K("saved"), MoNoticeKind.Success);
    }

    private protected void Warn(string message)
    {
        if (!IsRetired) Notices.Publish(message, MoNoticeKind.Warning);
    }

    private protected Task<bool> ConfirmAsync(string title, string description, string confirm) =>
        _dialogs.ConfirmAsync(title, description, confirm, compact: true);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var retirement = _lifetime.RetireAsync().AsTask();
        var dialogs = _dialogs?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        await Task.WhenAll(retirement, dialogs, _polling ?? Task.CompletedTask);
    }
}
