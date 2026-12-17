using Monica.UI.Hosting;
using Microsoft.AspNetCore.Components;
using Monica.Configuration.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.Core.Results;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.Configuration.UI.Dialogs;

/// <summary>Displays a JSON configuration file with active Managed and Startup sensitive paths masked by default.</summary>
/// <remarks>Retirement and changed parameters reject late adoption and drain actual tokenless reads.</remarks>
public partial class ConfigurationSourceFileDialog
{
    [CascadingParameter] private MoDialogSession? Dialog { get; set; }
    /// <summary>Shows an inline sheet for a URL-selected source.</summary>
    [Parameter] public bool Open { get; set; }
    /// <summary>Clears the inline owner's file selection after dismissal.</summary>
    [Parameter] public EventCallback Closed { get; set; }
    /// <summary>Gets or sets the exact runtime source identity without trimming or normalization.</summary>
    [Parameter, EditorRequired] public string SourceKey { get; set; } = string.Empty;

    private readonly OperationLifetime _operations = new();
    private ConfigurationSourceFileState? _state;
    private IReadOnlyList<ConfigurationDefinition> _activeDefinitions = [];
    private string? _requestedSourceKey;
    private bool _revealSensitive;
    private bool _hasSensitiveContent;
    private string _formattedContent = string.Empty;
    private bool _definitionsLoading;
    private bool _definitionsReady;
    private string? _definitionError;
    private long _loadGeneration;
    private ConfigurationSourceFileView? _fileView => _state?.Read.Value;
    private string? _error => _definitionError ?? _state?.Read.Error;
    private bool _loading => (_state?.Read.Loading ?? true) || _definitionsLoading;

    private string EyeLabel => L[_revealSensitive ? "Sensitive:Actions:Hide" : "Sensitive:Actions:Reveal"].Value;

    protected override async Task OnInitializedAsync()
    {
        if (Dialog is not null && !Dialog.TryRegisterRetirement(() => RetireAsync().AsTask()))
        {
            await RetireAsync();
            return;
        }
        _state = new(Facade, L["Common:Errors:LoadFailed"], _operations);
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_operations.IsRetired) return;
        if (!Open && Dialog is null)
        {
            ++_loadGeneration;
            _requestedSourceKey = null;
            _definitionsReady = false;
            _definitionsLoading = false;
            if (_revealSensitive)
            {
                _revealSensitive = false;
                RebuildFormattedContent();
            }

            return;
        }

        if (string.Equals(_requestedSourceKey, SourceKey, StringComparison.Ordinal)) return;
        var sourceKey = SourceKey;
        var generation = ++_loadGeneration;
        _requestedSourceKey = sourceKey;
        _definitionsReady = false;
        _definitionError = null;
        _activeDefinitions = [];
        _revealSensitive = false;
        _hasSensitiveContent = false;
        _formattedContent = string.Empty;
        try
        {
            await LoadAllActiveDefinitionsAsync(generation);
            if (_operations.IsRetired || generation != _loadGeneration || !_definitionsReady) return;
            await _state!.LoadAsync(sourceKey);
            if (!_operations.IsRetired && generation == _loadGeneration)
            {
                RebuildFormattedContent();
            }
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
    }

    private async Task LoadAllActiveDefinitionsAsync(long generation)
    {
        if (_operations.IsRetired) return;
        _definitionsLoading = true;
        try
        {
            await _operations.RunAsync(async token =>
            {
                var keys = await ResolveActiveDefinitionKeysAsync();
                token.ThrowIfCancellationRequested();
                var loaded = new List<ConfigurationDefinition>(keys.Count);
                foreach (var key in keys)
                {
                    token.ThrowIfCancellationRequested();
                    var detailResult = await Facade.GetDefinitionAsync(key);
                    if (detailResult.IsFailure() || detailResult.Data?.Definition is not { } definition)
                        throw new InvalidOperationException(L["Common:Errors:LoadFailed"].Value);
                    loaded.Add(definition);
                }

                _operations.TryApply(() =>
                {
                    if (generation != _loadGeneration) return;
                    _activeDefinitions = loaded;
                    _definitionsReady = true;
                });
            });
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
        catch (Exception) when (!_operations.IsRetired)
        {
            if (generation == _loadGeneration) _definitionError = L["Common:Errors:LoadFailed"].Value;
        }
        finally
        {
            if (!_operations.IsRetired && generation == _loadGeneration) _definitionsLoading = false;
        }
    }

    private async Task<IReadOnlyList<string>> ResolveActiveDefinitionKeysAsync()
    {
        var summaries = await Facade.GetDefinitionsAsync();
        if (!summaries.IsFailure() && summaries.Data is { } summaryList)
        {
            return summaryList
                .Where(static summary => summary.LifecycleState == ConfigurationDefinitionLifecycleState.Active)
                .Select(static summary => summary.DefinitionKey)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        var catalog = await Facade.GetDefinitionCatalogAsync();
        if (!catalog.IsFailure() && catalog.Data is { StoreDiagnostic: null } catalogData)
        {
            var active = catalogData.Definitions
                .Where(static summary => summary.LifecycleState == ConfigurationDefinitionLifecycleState.Active).ToArray();
            if (active.All(static summary => summary.CanManage))
                return active.Select(static summary => summary.DefinitionKey)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        throw new InvalidOperationException(L["Common:Errors:LoadFailed"].Value);
    }

    private void ToggleRevealSensitive()
    {
        if (!_definitionsReady || _error is not null) return;
        _revealSensitive = !_revealSensitive;
        RebuildFormattedContent();
    }

    private void RebuildFormattedContent()
    {
        if (!_definitionsReady || _fileView is null)
        {
            _formattedContent = string.Empty;
            _hasSensitiveContent = false;
            return;
        }

        _formattedContent = ConfigurationJsonDisplayFormatter.FormatSourceFile(
            _fileView.Content,
            _activeDefinitions,
            ConfigurationDisplayValue.Mask,
            _revealSensitive,
            out _hasSensitiveContent);
    }

    private Task SheetChanged(bool open) => open ? Task.CompletedTask : Close();

    private Task Close()
    {
        if (_operations.IsRetired) return Task.CompletedTask;
        if (_revealSensitive)
        {
            _revealSensitive = false;
            RebuildFormattedContent();
        }

        if (Dialog is null) return Closed.InvokeAsync();
        Dialog.Cancel();
        return Task.CompletedTask;
    }

    /// <summary>Joins actual file-read completion without disposing borrowed services.</summary>
    public ValueTask DisposeAsync() => RetireAsync();

    private ValueTask RetireAsync() => _operations.RetireAsync();
}
