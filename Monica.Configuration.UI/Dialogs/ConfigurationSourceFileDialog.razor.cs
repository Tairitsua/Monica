using Microsoft.AspNetCore.Components;
using Monica.Configuration.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using MudBlazor;

namespace Monica.Configuration.UI.Dialogs;

/// <summary>Displays the facade's known-schema-redacted JSON file view for an exact source key.</summary>
/// <remarks>Retirement and changed parameters reject late adoption and drain actual tokenless reads.</remarks>
public partial class ConfigurationSourceFileDialog
{
    [CascadingParameter] private IMudDialogInstance? MudDialog { get; set; }
    /// <summary>Shows an inline sheet for a URL-selected source.</summary>
    [Parameter] public bool Open { get; set; }
    /// <summary>Clears the inline owner's file selection after dismissal.</summary>
    [Parameter] public EventCallback Closed { get; set; }
    /// <summary>Gets or sets the exact runtime source identity without trimming or normalization.</summary>
    [Parameter, EditorRequired] public string SourceKey { get; set; } = string.Empty;
    private readonly ConfigurationOperationLifetime _operations = new();
    private ConfigurationSourceFileState? _state;
    private string? _requestedSourceKey;
    private ConfigurationSourceFileView? _fileView => _state?.Read.Value;
    private string? _error => _state?.Read.Error;
    private bool _loading => _state?.Read.Loading ?? true;

    protected override void OnInitialized() => _state = new(Facade, L["Common:Errors:LoadFailed"], _operations, Visibility.ShowSensitiveValues);

    protected override async Task OnParametersSetAsync()
    {
        if (_operations.IsRetired || string.Equals(_requestedSourceKey, SourceKey, StringComparison.Ordinal)) return;
        var sourceKey = SourceKey;
        _requestedSourceKey = sourceKey;
        try { await _state!.LoadAsync(sourceKey); }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
    }

    private Task SheetChanged(bool open) => open ? Task.CompletedTask : Close();

    private Task Close()
    {
        if (_operations.IsRetired) return Task.CompletedTask;
        if (MudDialog is null) return Closed.InvokeAsync();
        MudDialog.Close();
        return Task.CompletedTask;
    }

    /// <summary>Joins actual file-read completion without disposing borrowed services.</summary>
    public ValueTask DisposeAsync() => _operations.RetireAsync();
}
