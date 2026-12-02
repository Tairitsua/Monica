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
    /// <summary>Gets the Configuration Diagnostics route.</summary>
    public const string PAGE_URL = ConfigurationUiRoutes.DEBUG_ROUTE;
    private readonly ConfigurationOperationLifetime _operations = new();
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
    private sealed record ProviderCount(ConfigurationSourceDescriptor Source, int Count, MoVisualRole Role);
    private IReadOnlyList<ProviderCount> ProviderGroups => _lines.Where(l => l.Source is not null)
        .GroupBy(l => l.Source!.SourceKey).OrderByDescending(g => g.Count())
        .Select(g => new ProviderCount(g.First().Source!, g.Count(), g.First().Source!.Kind switch
        {
            ConfigurationSourceKind.MonicaEffectiveStore => MoVisualRole.Primary,
            ConfigurationSourceKind.JsonFile => MoVisualRole.Info,
            ConfigurationSourceKind.EnvironmentVariables => MoVisualRole.Warning,
            ConfigurationSourceKind.CommandLine => MoVisualRole.Success,
            _ => MoVisualRole.Neutral
        })).ToArray();
    private string SafeOutput => string.Join(Environment.NewLine, FilteredLines.Select(line => line.GetDisplayText(Visibility.ShowSensitiveValues) + (line.Source is null ? string.Empty : $" ({line.Source.DisplayName})")));
    private void SetSearch(string? text) => Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("q", string.IsNullOrWhiteSpace(text) ? null : text), replace: true);
    private void SetProvider(string? key) => Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("provider", Provider == key ? null : key), replace: true);
    private void ToggleSensitiveFilter() => Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("sensitive", Sensitive == true ? null : (bool?)true), replace: true);
    private ApplicationDebugModeState? _debugModeState;
    private string? _debugModeError;

    private IReadOnlyList<ConfigurationDebugLine> _lines => _state?.Read.Value ?? _state?.Read.StaleValue ?? [];
    private IReadOnlySet<int> _revealedLines => _state?.RevealedLines ?? EmptyRevealedLines;
    private bool _loading => _state?.Read.Loading ?? true;
    private bool _hasLoadedDebugView => _state?.Read.HasLoaded == true || _state?.Read.StaleValue is not null;
    private string? _loadError => _state?.Read.Error;
    private DateTimeOffset? _debugObservedAtUtc => _state?.Read.ObservedAtUtc ?? _state?.Read.StaleAt;
    private IEnumerable<ConfigurationDebugLine> FilteredLines => _lines.Where(l => (Sensitive != true || l.IsSensitive) &&
        (Provider is null || Provider == l.Source?.SourceKey) && IsMatch(l));
    private int SensitiveLineCount => _lines.Count(static line => line.IsSensitive);

    protected override async Task OnInitializedAsync()
    {
        _state = new(Facade, L["Common:Errors:LoadFailed"], _operations);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_operations.IsRetired || _state is null) return;
        try
        {
            var policy = Facade.GetDebugModeState();
            var failure = policy;
            _debugModeState = policy.Data;
            _debugModeError = policy.IsFailure() || _debugModeState is null
                ? failure.Message ?? L["Common:Errors:LoadFailed"] : null;
            await _state.LoadAsync();
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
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
        || (Visibility.ShowSensitiveValues ? line.RawText : line.SearchText).Contains(Search, StringComparison.OrdinalIgnoreCase)
        || line.Source?.DisplayName.Contains(Search, StringComparison.OrdinalIgnoreCase) == true;

    private void ToggleSensitiveLine(int lineIndex) => _state?.ToggleSensitiveLine(lineIndex);

    /// <summary>Rejects new work and joins actual read completion; repeated calls share the same teardown.</summary>
    public ValueTask DisposeAsync() => _operations.RetireAsync();
}
