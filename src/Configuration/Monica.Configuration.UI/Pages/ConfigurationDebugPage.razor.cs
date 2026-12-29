using Monica.UI.Hosting;
using Microsoft.AspNetCore.Components;
using Monica.Configuration.Models;
using Monica.UI.Shared.Components.Visual;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.Core.Configuration;
using Monica.Core.Results;

namespace Monica.Configuration.UI.Pages;

/// <summary>Displays the current raw Microsoft configuration debug view with deliberate credential reveal.</summary>
/// <remarks>
/// Credential-like masking is heuristic, not complete schema redaction. Each page owns its read lifetime;
/// custom owners must await DisposeAsync. Retirement drains actual tokenless reads without disposing the facade.
/// </remarks>
public partial class ConfigurationDebugPage
{
    private readonly OperationLifetime _operations = new();
    private static readonly IReadOnlySet<int> EmptyRevealedLines = new HashSet<int>();
    private ConfigurationDebugPageState? _state;
    [SupplyParameterFromQuery(Name = "q")] private string? Search { get; set; }
    [SupplyParameterFromQuery(Name = "provider")] private string? Provider { get; set; }
    [SupplyParameterFromQuery(Name = "sensitive")] private bool? Sensitive { get; set; }

    private MoVisualRole PolicyRole => _debugModeState?.CandidateError is not null ? MoVisualRole.Error
        : _debugModeState?.RequiresRestart == true ? MoVisualRole.Warning : MoVisualRole.Success;
    private string PolicyKey => PolicyRole switch
    {
        MoVisualRole.Error => "Console:Debug:PolicyInvalid", MoVisualRole.Warning => "Console:Debug:PolicyRestart", _ => "Console:Debug:PolicySynced"
    };
    private sealed record ProviderCount(ConfigurationSourceDescriptor Source, int Count);
    private IReadOnlyList<ProviderCount> ProviderGroups { get; set; } = [];
    private string SafeOutput => string.Join(Environment.NewLine, FilteredLines.Select(line => line.GetDisplayText(revealed: false) + (line.Source is null ? string.Empty : $" ({line.Source.DisplayName})")));
    private ApplicationDebugModeState? _debugModeState;
    private string? _debugModeError;

    private IReadOnlyList<ConfigurationDebugLine> _lines => _state?.Read.Value ?? _state?.Read.StaleValue ?? [];
    private IReadOnlySet<int> _revealedLines => _state?.RevealedLines ?? EmptyRevealedLines;
    private bool _loading;
    private bool _hasLoadedDebugView => _state?.Read.HasLoaded == true || _state?.Read.StaleValue is not null;
    private string? _loadError => _state?.Read.Error;
    private DateTimeOffset? _debugObservedAtUtc => _state?.Read.ObservedAtUtc ?? _state?.Read.StaleAt;
    private IEnumerable<ConfigurationDebugLine> FilteredLines => _lines.Where(l => (Sensitive != true || l.IsSensitive) &&
        (Provider is null || Provider == l.Source?.SourceKey) && IsMatch(l));
    private int SensitiveLineCount => _lines.Count(static line => line.IsSensitive);

    protected override async Task OnInitializedAsync()
    {
        _state = new(Diagnostics, L["Common:Errors:LoadFailed"], _operations);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_operations.IsRetired || _state is null || _loading) return;
        _loading = true;
        try
        {
            await _operations.RunAsync(async token =>
            {
                // Start the stream read first so a refresh closes every reveal immediately.
                await _state.LoadAsync();
                if (_operations.IsRetired) return;
                ProviderGroups = _lines.Where(line => line.Source is not null)
                    .GroupBy(line => line.Source!.SourceKey)
                    .Select(group => new ProviderCount(group.First().Source!, group.Count()))
                    .OrderByDescending(group => group.Source.PriorityIndex).ToArray();

                var policy = await Diagnostics.GetDebugModeStateAsync(token);
                if (_operations.IsRetired) return;
                _debugModeState = policy.Data;
                _debugModeError = policy.IsFailure() || _debugModeState is null
                    ? policy.Message ?? L["Common:Errors:LoadFailed"] : null;
            });
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
        finally { _loading = false; }
    }

    private string FormatDebugMode(bool? enabled) => enabled switch
    {
        true => L["Debug:Policy:Enabled"],
        false => L["Debug:Policy:Disabled"],
        null => L["Debug:Policy:Unavailable"]
    };

    private string FormatPolicySource(string? source) => source switch
    {
        "Code" => L["Debug:Policy:SourceCode"],
        "Default" => L["Debug:Policy:SourceDefault"],
        null => L["Debug:Policy:Unavailable"],
        _ => source
    };

    private bool IsMatch(ConfigurationDebugLine line) => string.IsNullOrWhiteSpace(Search)
        || line.SearchText.Contains(Search, StringComparison.OrdinalIgnoreCase)
        || line.Source?.DisplayName.Contains(Search, StringComparison.OrdinalIgnoreCase) == true;

    private void ToggleSensitiveLine(int lineIndex) => _state?.ToggleSensitiveLine(lineIndex);

    /// <summary>Rejects new work and joins actual read completion; repeated calls share the same teardown.</summary>
    public ValueTask DisposeAsync() => _operations.RetireAsync();
}
