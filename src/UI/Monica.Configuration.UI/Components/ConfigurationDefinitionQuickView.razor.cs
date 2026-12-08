using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.UI.Shared.Components.Visual;

namespace Monica.Configuration.UI.Components;

public partial class ConfigurationDefinitionQuickView
{
    private const int LiveTab = 0;
    private const int SourceTab = 1;
    private const int HistoryTab = 3;
    private const int HistoryPageSize = 20;

    private readonly ConfigurationOperationLifetime _lifetime = new();
    private readonly string _focusHeading = $"cfg-field-{Guid.NewGuid():N}";
    private Task? _definitionLoad;
    private ConfigurationDefinitionState? _state;
    private ConfigurationHistoryPageResult? _history;
    private ConfigurationHistoryPageResult? _fieldHistory;
    private ConfigurationDefinitionPublicationOverview? _publication;
    private IReadOnlyList<ConfigurationDefinitionSourceContribution>? _sources;
    private IReadOnlyList<ConfigurationRuntimeValidationIssue> _issues = [];
    private IReadOnlyList<ConfigurationEffectiveValue> _fields = [];
    private IReadOnlyDictionary<string, ConfigurationDefinition> _auditDefinitions =
        new Dictionary<string, ConfigurationDefinition>(StringComparer.OrdinalIgnoreCase);
    private ConfigurationSourceChain? _chain;
    private ConfigurationValidationDefinitionReport? _validation;
    private ConfigurationDefinitionReloadStatus? _reload;
    private ConfigurationEffectiveValue? _nestedValue;
    private LogicalPath? _focusedPath;
    private string? _requestedFocus;
    private bool _loading = true;
    private bool _missing;
    private bool _focusLoading;
    private bool _fieldHistoryLoading;
    private bool _fieldHistoryOnly;
    private int _activeTab = LiveTab;
    private long _focusGeneration;
    private readonly HashSet<string> _revealedCodeIssues = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedRemovedHistory = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the stable definition key inspected in this sheet.</summary>
    [Parameter, EditorRequired] public string DefinitionKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional logical or projected runtime path from the current URL.</summary>
    [Parameter] public string? FocusPath { get; set; }

    private bool IsRetired => _publication?.LifecycleState == ConfigurationDefinitionLifecycleState.Retired;
    private ConfigurationEffectiveValue? FocusedValue => _nestedValue ??
        _state?.EffectiveValues.FirstOrDefault(value => value.LogicalPath.Equals(_focusedPath));
    private bool ShowNestedField => FocusedValue is { } value && !_fields.Any(item => item.LogicalPath.Equals(value.LogicalPath));
    private int FieldCount => _fields.Count + (ShowNestedField ? 1 : 0);
    private IEnumerable<ConfigurationEffectiveValue> VisibleFields =>
        ShowNestedField && FocusedValue is { } value ? _fields.Append(value) : _fields;
    private int DraftCount => Drafts.GetScope(DefinitionKey, LogicalPath.Root).Count;
    private string EditorLink => ConfigurationUiRoutes.State(DefinitionKey, _focusedPath);
    private string HistoryLink => ConfigurationUiRoutes.History(DefinitionKey, _focusedPath);
    private bool IsHistoryRoute => new Uri(Navigation.Uri).AbsolutePath.EndsWith(ConfigurationUiRoutes.HISTORY_ROUTE, StringComparison.OrdinalIgnoreCase);

    private string VersionLabel
    {
        get
        {
            var runtime = _reload?.RuntimeLoadedVersion;
            var store = _reload?.EffectiveStoreVersion ?? _state?.EffectiveValueVersion;
            if (runtime is null && store is null) return "—";
            if (_reload?.Status == ConfigurationReloadVersionStatus.Current)
                return L["Console:QuickView:RuntimeAligned", store?.ToString() ?? "—"];
            return L[_reload?.Status == ConfigurationReloadVersionStatus.Stale
                    ? "Console:QuickView:RuntimeLagging"
                    : "Console:QuickView:RuntimeVersions",
                runtime is { } loaded ? $"v{loaded}" : "—", store is { } saved ? $"v{saved}" : "—"];
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        _definitionLoad ??= _lifetime.RunAsync(LoadDefinitionAsync);
        if (string.Equals(_requestedFocus, FocusPath, StringComparison.Ordinal))
        {
            await _definitionLoad;
            return;
        }

        var requested = _requestedFocus = FocusPath;
        var generation = ++_focusGeneration;
        _focusedPath = null;
        _nestedValue = null;
        _chain = null;
        _fieldHistory = null;
        _fieldHistoryLoading = false;
        _fieldHistoryOnly = false;
        _focusLoading = requested is not null;

        await _definitionLoad;
        if (_lifetime.IsRetired || generation != _focusGeneration) return;
        if (_state is not { } state || requested is null)
        {
            _focusLoading = false;
            return;
        }

        _focusedPath = state.EffectiveValues.FirstOrDefault(value =>
            string.Equals(value.ConfigurationPath, requested, StringComparison.OrdinalIgnoreCase))?.LogicalPath
            ?? ResolveFocus(state.Definition, requested);

        var path = _focusedPath;
        if (path is null || FindNode(state.Definition.Root, path) is null)
        {
            _focusLoading = false;
            return;
        }

        await _lifetime.RunAsync(async token =>
        {
            var nested = FocusedValue is null
                ? Facade.GetEffectiveValueAsync(DefinitionKey, path)
                : null;
            var chain = state.Definition.Origin == ConfigurationDefinitionOrigin.LocalScan
                ? Facade.GetSourceChainAsync(DefinitionKey, path)
                : null;

            var valueResult = nested is null ? null : await nested;
            var chainResult = chain is null ? null : await chain;
            token.ThrowIfCancellationRequested();
            if (generation != _focusGeneration) return;

            if (valueResult?.Data is { } value && (value.SnapshotValue is not null || value.IsSensitive || value.EffectiveSource is not null))
                _nestedValue = value;
            _chain = chainResult?.Data;
            _focusLoading = false;
        });
    }

    private async Task LoadDefinitionAsync(CancellationToken token)
    {
        var state = Facade.GetDefinitionStateAsync(DefinitionKey);
        var history = Facade.QueryHistoryPageAsync(new() { DefinitionKey = DefinitionKey, PageSize = HistoryPageSize });
        await Task.WhenAll(state, history);
        token.ThrowIfCancellationRequested();
        _history = (await history).Data;
        _state = (await state).Data;

        if (_state is { Definition: var definition })
        {
            var sources = Facade.GetDefinitionSourceContributionsAsync(DefinitionKey);
            var governance = Facade.GetDefinitionPublicationOverviewAsync(DefinitionKey);
            var validation = Facade.GetRuntimeValidationReportAsync(token);
            var reload = definition.Kind == ConfigurationKind.Managed ? Facade.GetRuntimeReloadStatusAsync() : null;
            await Task.WhenAll(sources, governance, validation, reload ?? Task.CompletedTask);
            token.ThrowIfCancellationRequested();

            _sources = (await sources).Data;
            _publication = (await governance).Data;
            var report = (await validation).Data;
            _issues = report?.Issues.Where(issue => SameDefinition(issue.DefinitionKey)).ToArray() ?? [];
            _validation = report?.DefinitionReports.FirstOrDefault(item => SameDefinition(item.DefinitionKey));
            _reload = reload is null ? null : (await reload).Data?.Definitions.FirstOrDefault(item => SameDefinition(item.DefinitionKey));
            _fields = _state.EffectiveValues.Where(value => FindNode(definition.Root, value.LogicalPath) is not
                { NodeKind: ConfigurationNodeKind.Object, Children.Count: > 0 }).ToArray();
            _auditDefinitions = new Dictionary<string, ConfigurationDefinition>(StringComparer.OrdinalIgnoreCase)
            {
                [definition.DefinitionKey] = definition
            };
        }
        else
        {
            var catalog = (await Facade.GetDefinitionCatalogAsync()).Data;
            token.ThrowIfCancellationRequested();
            _missing = catalog is { StoreDiagnostic: null } && catalog.Definitions.All(item => !SameDefinition(item.DefinitionKey));
        }
        _loading = false;
    }

    private bool SameDefinition(string key) => string.Equals(key, DefinitionKey, StringComparison.OrdinalIgnoreCase);

    private void SelectField(ConfigurationEffectiveValue value)
    {
        if (!_lifetime.IsRetired && !IsFocused(value))
            Navigation.NavigateTo(Navigation.Inspect(DefinitionKey, value.LogicalPath.ToCanonicalString()), replace: true);
    }

    private bool IsFocused(ConfigurationEffectiveValue value) => value.LogicalPath.Equals(_focusedPath);

    private void OpenChain() => _activeTab = SourceTab;

    private async Task OpenFieldHistoryAsync()
    {
        if (FocusedValue is not { } value || _lifetime.IsRetired) return;
        _activeTab = HistoryTab;
        _fieldHistoryOnly = true;
        if (_fieldHistory is not null || _fieldHistoryLoading) return;

        var generation = _focusGeneration;
        _fieldHistoryLoading = true;
        await _lifetime.RunAsync(async token =>
        {
            var page = await Facade.QueryHistoryPageAsync(new()
            {
                DefinitionKey = DefinitionKey, LogicalPath = value.LogicalPath, PageSize = HistoryPageSize
            });
            token.ThrowIfCancellationRequested();
            if (generation != _focusGeneration) return;
            _fieldHistory = page.Data;
            _fieldHistoryLoading = false;
        });
    }

    private void ShowAllHistory() => _fieldHistoryOnly = false;

    private static ConfigurationNodeDefinition? FindNode(ConfigurationNodeDefinition root, LogicalPath path)
    {
        ConfigurationNodeDefinition? node = root;
        foreach (var segment in path.Segments)
        {
            node = segment switch
            {
                PropertySegment property => node.Children.FirstOrDefault(child =>
                    string.Equals(child.Name, property.Name, StringComparison.OrdinalIgnoreCase)),
                DictionaryKeySegment => node.DictionaryTemplate?.ValueTemplate,
                ListItemKeySegment or ListIndexSegment => node.ListTemplate?.ItemTemplate,
                _ => null
            };
            if (node is null) break;
        }
        return node;
    }

    private static LogicalPath? ResolveFocus(ConfigurationDefinition definition, string focus)
    {
        if (!focus.StartsWith(definition.SectionPath + ":", StringComparison.OrdinalIgnoreCase))
        {
            try { return LogicalPath.Parse(focus); }
            catch (FormatException) { return null; }
        }

        var node = definition.Root;
        var path = LogicalPath.Root;
        foreach (var part in focus[(definition.SectionPath.Length + 1)..].Split(':'))
        {
            ConfigurationPathSegment segment;
            if (node.NodeKind == ConfigurationNodeKind.Object && node.Children.FirstOrDefault(child =>
                    string.Equals(child.Name, part, StringComparison.OrdinalIgnoreCase)) is { } property)
            {
                node = property;
                segment = new PropertySegment(property.Name);
            }
            else if (node.DictionaryTemplate is { } dictionary)
            {
                node = dictionary.ValueTemplate;
                segment = new DictionaryKeySegment(part);
            }
            else if (node.ListTemplate is { } list && int.TryParse(part, out var index) && index >= 0)
            {
                node = list.ItemTemplate;
                segment = new ListIndexSegment(index);
            }
            else return null;

            path = path.Append(segment);
        }
        return path;
    }

    private string FieldName(ConfigurationEffectiveValue value, ConfigurationNodeDefinition? node)
    {
        var path = ConfigurationUiSensitivity.MaskPath(value.LogicalPath, _state?.Definition.Root);
        return path.Segments.LastOrDefault() switch
        {
            DictionaryKeySegment key => key.Key,
            ListItemKeySegment or ListIndexSegment => path.ToCanonicalString(),
            _ => node?.DisplayName ?? node?.Name ?? path.ToCanonicalString()
        };
    }

    private static string ShortType(string name)
    {
        var type = name.Split(',', 2)[0];
        return type[(Math.Max(type.LastIndexOf('.'), type.LastIndexOf('+')) + 1)..];
    }

    private static string ValidationCapabilityKey(ConfigurationValidationCapability capability) => capability switch
    {
        ConfigurationValidationCapability.PortableOnly => "Validation:CapabilityPortableOnly",
        ConfigurationValidationCapability.ObjectCode => "Validation:CapabilityObjectCode",
        _ => "Validation:CapabilityUnknown"
    };

    private ConfigurationRuntimeValidationIssue[] FieldIssues(ConfigurationEffectiveValue value) =>
        (value.StartupCandidate?.ValidationReport.Issues ?? _issues)
        .Where(issue => issue.LogicalPath.Equals(value.LogicalPath) || issue.LogicalPaths.Contains(value.LogicalPath))
        .ToArray();

    private bool HasCompleteFieldValidation(ConfigurationEffectiveValue value) =>
        value.StartupCandidate is { } candidate ? candidate.ValidationReport.IsValid : _validation?.IsValid == true;

    private MoVisualRole FieldValidationRole(ConfigurationEffectiveValue value, bool hasIssues) =>
        hasIssues || value.StartupCandidate?.ValidationReport is { IsSchemaValid: false }
            ? MoVisualRole.Error
            : HasCompleteFieldValidation(value) ? MoVisualRole.Success : MoVisualRole.Neutral;

    private string FieldValidationKey(ConfigurationEffectiveValue value, bool hasIssues) =>
        FieldValidationRole(value, hasIssues) switch
        {
            MoVisualRole.Error => "Console:InvalidField",
            MoVisualRole.Success => "Console:QuickView:Valid",
            _ => "Console:QuickView:ValidationUnavailable"
        };

    private static MoVisualRole ReloadRole(ConfigurationReloadBehavior behavior) => behavior switch
    {
        ConfigurationReloadBehavior.OnlineReloadable => MoVisualRole.Success,
        ConfigurationReloadBehavior.RequiresRestart => MoVisualRole.Warning,
        ConfigurationReloadBehavior.StaticAfterStartup => MoVisualRole.Info,
        _ => MoVisualRole.Neutral
    };

    private bool IsExternalOverride(ConfigurationEffectiveValue value) => _state?.Definition.Kind == ConfigurationKind.Managed &&
        value.EffectiveSource is { Kind: not ConfigurationSourceKind.MonicaEffectiveStore };

    private PendingChange? FindDraft(ConfigurationEffectiveValue value) => Drafts.Get(DefinitionKey, value.LogicalPath);

    private static bool IsValueSensitive(ConfigurationDefinition definition, ConfigurationEffectiveValue value) =>
        value.IsSensitive || ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(definition.Root, value.LogicalPath);

    private bool IsContributionSensitive(ConfigurationSourceValue contribution)
    {
        if (!ConfigurationUiSensitivity.HasNonEmptyDisplayValue(contribution.DisplayValue))
        {
            return false;
        }

        return contribution.IsSensitive
               || (_state is { Definition: var definition }
                   && _focusedPath is not null
                   && ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(definition.Root, _focusedPath));
    }

    private static bool IsSensitiveRuntimeCodeIssue(ConfigurationDefinition definition, ConfigurationRuntimeValidationIssue issue) =>
        issue.Kind == ConfigurationValidationIssueKind.Code
        && (issue.IsSensitive || ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(definition.Root, issue.LogicalPath));

    private void ToggleCodeIssue(string key)
    {
        if (!_revealedCodeIssues.Remove(key)) _revealedCodeIssues.Add(key);
    }

    private void ToggleRemovedHistory(string historyId)
    {
        if (!_expandedRemovedHistory.Remove(historyId)) _expandedRemovedHistory.Add(historyId);
    }

    private string? RawDraftValue(PendingChange draft)
    {
        if (draft.MutationKind == ConfigurationMutationKind.Remove)
        {
            return L["Mutation:Kinds:Remove"].Value;
        }

        if (draft.IsSensitive)
        {
            return UnwrapJsonScalar(draft.NewValue.Json);
        }

        return draft.NewDisplayValue ?? draft.NewValue.Json;
    }

    private string? RawCandidateDisplay(ConfigurationEffectiveValue value)
    {
        return value.StartupCandidate?.DisplayValue;
    }

    private string? RawDisplay(ConfigurationDefinition definition, ConfigurationEffectiveValue value)
    {
        if (value.SnapshotValue?.Json is not { Length: > 0 } json)
        {
            return value.DisplayValue;
        }

        if (json is "null") return null;
        if (json is "true" or "false") return json;
        if (json[0] is not ('{' or '[')) return value.DisplayValue ?? UnwrapJsonScalar(json);

        if (IsValueSensitive(definition, value))
        {
            return json;
        }

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind == JsonValueKind.Object)
        {
            var entries = document.RootElement.EnumerateObject().ToArray();
            if (entries.Length == 0) return "{}";
            if (entries.Any(entry => entry.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array))
                return L["Console:QuickView:Collection", entries.Length, string.Join(", ", entries.Select(entry => entry.Name))];
            return string.Join(", ", entries.Select(entry => $"{entry.Name}={entry.Value}"));
        }

        if (document.RootElement.EnumerateArray().Any(item => item.ValueKind is JsonValueKind.Object or JsonValueKind.Array))
            return L["Console:QuickView:ListCount", document.RootElement.GetArrayLength()];
        return $"[{string.Join(", ", document.RootElement.EnumerateArray())}]";
    }

    private static string? UnwrapJsonScalar(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => document.RootElement.GetString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => json
            };
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private void Dismiss()
    {
        if (!_lifetime.IsRetired) Navigation.NavigateTo(Navigation.Inspect(null), replace: true);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _lifetime.RetireAsync();
}
