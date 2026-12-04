using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Configuration.UI.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.Core.Results;

namespace Monica.Configuration.UI.Dialogs;

/// <summary>
/// Dialog backing logic for structured object, dictionary, and list configuration editing.
/// </summary>
/// <remarks>Inputs are captured when the native dialog opens. The result stages path mutations; it does not persist them
/// or establish complete aggregate validity. The dialog owns and drains only its scrolling and local draft.</remarks>
public partial class ComplexValueEditorDialog : IAsyncDisposable
{
    [CascadingParameter] private IMudDialogInstance MudDialog { get; set; } = null!;
    [Inject] private IJSRuntime JSRuntime { get; set; } = null!;
    [Inject] private ConfigurationFacade Facade { get; set; } = null!;
    [Inject] private ConfigurationStateStore StateStore { get; set; } = null!;

    /// <summary>Gets the authoritative schema owner for this staged fragment.</summary>
    [Parameter, EditorRequired] public ConfigurationDefinition Definition { get; set; } = null!;
    /// <summary>Gets the exact collection scope; nested navigation never changes the persistence owner.</summary>
    [Parameter, EditorRequired] public ConfigurationNodeDefinition Node { get; set; } = null!;
    /// <summary>Gets the captured effective JSON and physical target/version evidence.</summary>
    [Parameter] public ConfigurationEffectiveValue? EffectiveValue { get; set; }
    /// <summary>Gets the paired editable scope snapshot carrying exact ownership, schema hash, and file revisions.</summary>
    [Parameter] public ConfigurationEditableScopeSnapshot? EditableScope { get; set; }
    /// <summary>Gets captured staged changes to preserve when constructing the local collection draft.</summary>
    [Parameter] public IReadOnlyList<PendingChange> PendingChanges { get; set; } = [];

    [Parameter] public LogicalPath? FocusPath { get; set; }
    [Parameter] public IReadOnlyList<ConfigurationValidationIssue> Issues { get; set; } = [];

    private ConfigurationEditableScopeSnapshot? _activeSnapshot;
    private ConfigurationDefinition ActiveDefinition => _activeSnapshot?.Definition ?? Definition;
    private ConfigurationNodeDefinition ActiveNode =>
        ConfigurationUiSensitivity.ResolveNode(ActiveDefinition.Root, Node.RelativePath) ?? Node;
    private ConfigurationEffectiveValue? ActiveEffectiveValue => _activeSnapshot?.Scope.Value ?? EffectiveValue;

    private string _entryFilter = "All";
    private bool _singleFocus;
    private bool _showMobilePatch;
    private bool _baselineUnavailable;
    private bool _baselineDrifted;
    private bool _reloadingSnapshot;
    private string? _reloadError;
    private bool _revealSensitive;
    private int _revealResetEpoch;
    private LogicalPath? _revealedPath;
    private readonly HashSet<LogicalPath> _collapsedEntries = [];
    private readonly ConditionalWeakTable<JsonNode, StrongBox<int>> _entryInstanceIds = new();
    private int _nextEntryInstanceId = 1;
    private readonly Dictionary<LogicalPath, string> _ownershipErrors = [];

    private IReadOnlyList<CollectionEntry> FilteredEntries => CurrentEntries.Where(MatchesEntryFilter).ToArray();
    private bool AllCollapsed => FilteredEntries.All(entry => _collapsedEntries.Contains(entry.Path));
    private IReadOnlyList<ConfigurationComplexDraftPatch> _patches = [];

    private bool ScopeHasSensitiveNodes =>
        ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(ActiveDefinition.Root, ActiveNode.RelativePath);

    private string EyeLabel => L[_revealSensitive ? "Sensitive:Actions:Hide" : "Sensitive:Actions:Reveal"].Value;

    private void ToggleRevealSensitive()
    {
        _revealSensitive = !_revealSensitive;
    }

    private void ResetSensitiveRevealState()
    {
        _revealSensitive = false;
        _revealResetEpoch++;
    }

    private bool MatchesEntryFilter(CollectionEntry entry) => _entryFilter switch
    {
        "Modified" => ChangesUnder(entry.Path) > 0,
        "Issues" => ErrorsUnder(entry.Path) > 0,
        _ => true
    };

    private int ChangesUnder(LogicalPath path) =>
        _patches.Count(patch => IsPrefix(path, patch.Path) || IsPrefix(patch.Path, path));

    private int ErrorsUnder(LogicalPath path) =>
        Issues.Count(issue => IsPrefix(path, issue.LogicalPath) || issue.LogicalPaths.Any(item => IsPrefix(path, item)))
        + _validationErrors.Keys.Count(issue => IsPrefix(path, LogicalPath.Parse(issue)))
        + _ownershipErrors.Keys.Count(issue => IsPrefix(path, issue) || IsPrefix(issue, path));

    private void ApplyEntryFilter(string filter)
    {
        _entryFilter = filter;
        if (!FilteredEntries.Any(entry => entry.IsSelected)) _selectedEntryKey = FilteredEntries.FirstOrDefault()?.SelectionKey;
        _pendingScrollEntryKey = _selectedEntryKey;
    }

    private void ResetEntryFilter() => ApplyEntryFilter("All");

    private void OnAddEntryKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Enter") AddEntry();
    }

    private void ActivateAnchorByDomKey(string domKey)
    {
        if (CurrentEntries.FirstOrDefault(entry => entry.DomKey == domKey || entry.SelectionKey == domKey) is not { } entry) return;
        ActivateAnchor(entry.SelectionKey);
    }

    private void ActivateAnchor(string key)
    {
        if (CurrentEntries.FirstOrDefault(entry => entry.SelectionKey == key) is not { } entry) return;
        if (!MatchesEntryFilter(entry)) _entryFilter = "All";
        _collapsedEntries.Remove(entry.Path);
        _revealedPath = null;
        SelectEntry(key);
    }

    private void SetBrowseMode(bool singleFocus)
    {
        _singleFocus = singleFocus;
        _pendingScrollEntryKey = _selectedEntryKey;
    }

    private void ToggleEntry(LogicalPath path)
    {
        if (!_collapsedEntries.Remove(path)) _collapsedEntries.Add(path);
    }

    private void ToggleCollapseAll()
    {
        var collapse = !AllCollapsed;
        foreach (var entry in FilteredEntries)
        {
            if (collapse) _collapsedEntries.Add(entry.Path);
            else _collapsedEntries.Remove(entry.Path);
        }
    }

    internal static DialogOptions Options => new() { MaxWidth = MaxWidth.False, CloseOnEscapeKey = true };

    private static string Pressed(bool value) => value ? "true" : "false";

    private readonly ConfigurationOperationLifetime _operations = new();
    private readonly object _retirementGate = new();
    private TaskCompletionSource? _retirement;
    private readonly List<PendingChange> _changes = [];
    private IReadOnlyList<PendingChange> _openingChanges = [];
    private readonly List<FocusFrame> _navigationStack = [];
    private readonly Dictionary<string, ScalarValidationError> _validationErrors = new(StringComparer.Ordinal);
    private JsonNode? _documentNode;
    private JsonNode? _originalDocumentNode;
    private JsonNode? _openingDocumentNode;
    private ConfigurationNodeDefinition _focusNode = null!;
    private LogicalPath _focusPath = LogicalPath.Root;
    private EditorMode _mode = EditorMode.Visual;
    private string? _selectedEntryKey;
    private string _newEntryKey = string.Empty;
    private string? _newEntryError;
    private string? _pendingScrollEntryKey;
    private ConfigurationScrollInteropSession? _scrollInteropSession;
    private DotNetObjectReference<ComplexValueEditorDialog>? _scrollObserver;
    private long? _valueVersion;

    private ConfigurationReloadBehavior EffectiveReloadBehavior => ActiveNode.ResolveEffectiveReloadBehavior(ActiveDefinition);

    private string ReloadBehaviorMessage =>
        ConfigurationReloadBehaviorFormatter.Description(EffectiveReloadBehavior, L);

    private bool RequiresNewEntryKey =>
        _focusNode.NodeKind == ConfigurationNodeKind.Dictionary
        || _focusNode is { NodeKind: ConfigurationNodeKind.List, ListTemplate.SupportsPerItemMutation: true };

    private string CollectionKindLabel => _focusNode.NodeKind switch
    {
        ConfigurationNodeKind.Dictionary => L["Dialogs:ComplexEditor:CollectionKinds:Dictionary"],
        ConfigurationNodeKind.List => L["Dialogs:ComplexEditor:CollectionKinds:List"],
        _ => string.Empty
    };

    private string AddEntryLabel => _focusNode.NodeKind switch
    {
        ConfigurationNodeKind.Dictionary => L["Dialogs:ComplexEditor:Actions:AddKey"],
        ConfigurationNodeKind.List => L["Dialogs:ComplexEditor:Actions:AddItem"],
        _ => string.Empty
    };

    private string NewEntryKeyLabel => _focusNode.NodeKind == ConfigurationNodeKind.Dictionary
        ? L["Dialogs:ComplexEditor:NewKey"]
        : L["Dialogs:ComplexEditor:NewItemKey"];

    private IReadOnlyList<CollectionEntry> CurrentEntries => BuildEntries();

    private CollectionEntry? SelectedEntry => CurrentEntries.FirstOrDefault(entry => entry.IsSelected);

    private string? SelectedEntryDomKey => SelectedEntry?.DomKey;

    private string StageButtonText => L["Dialogs:ComplexEditor:Actions:StageCount", _patches.Count];

    private bool CanReset => !_baselineDrifted && !_baselineUnavailable
                             && (_validationErrors.Count > 0 || !ConfigurationPendingBaselineVerifier.NormalizedJsonOrderedEquals(_openingDocumentNode, _documentNode));

    private bool CanStage => !_operations.IsRetired && !_baselineDrifted && !_baselineUnavailable
                             && (_patches.Count > 0 || _openingChanges.Count > 0)
                             && _validationErrors.Count == 0 && _ownershipErrors.Count == 0;

    protected override void OnInitialized()
    {
        _activeSnapshot = EditableScope;
        InitializeDocumentFromState(PendingChanges);
        if (FocusPath is { } target && !_baselineUnavailable && !_baselineDrifted) RevealPath(target);
    }

    private void InitializeDocumentFromState(IReadOnlyList<PendingChange> incomingPendingChanges)
    {
        _valueVersion = _activeSnapshot is not null
            ? ConfigurationContainerSourceOwnership.ResolveEffectiveStoreVersion(_activeSnapshot)
            : ActiveEffectiveValue is not null
                ? ConfigurationContainerSourceOwnership.ResolveEffectiveStoreVersion(ActiveEffectiveValue)
                : null;
        _baselineUnavailable = ActiveEffectiveValue is { SnapshotValue: null, DisplayValue: null };
        _focusNode = ActiveNode;
        _focusPath = ActiveNode.RelativePath;
        _originalDocumentNode = ParseInitialDocument();
        _openingChanges = incomingPendingChanges
            .Where(change => ConfigurationPendingValueDocumentBuilder.IsInScope(change, ActiveDefinition.DefinitionKey, ActiveNode.RelativePath))
            .OrderBy(change => change.LogicalPath.ToCanonicalString(), StringComparer.Ordinal)
            .ToArray();
        _baselineDrifted = ConfigurationPendingBaselineVerifier.HasDrift(_openingChanges, _activeSnapshot);
        _changes.Clear();
        _validationErrors.Clear();
        _ownershipErrors.Clear();
        _navigationStack.Clear();
        _collapsedEntries.Clear();
        _entryFilter = "All";

        if (_baselineDrifted || _baselineUnavailable)
        {
            _openingDocumentNode = _originalDocumentNode?.DeepClone();
            _documentNode = _originalDocumentNode?.DeepClone();
            _patches = [];
            SelectFirstEntry();
            return;
        }

        if (_openingChanges.Count == 0)
        {
            _openingDocumentNode = _originalDocumentNode?.DeepClone();
        }
        else if (ConfigurationPendingValueDocumentBuilder.TryApplyKnownPendingChanges(
                     ActiveNode, ActiveDefinition.DefinitionKey, _originalDocumentNode, _openingChanges, out var applied))
        {
            _openingDocumentNode = applied;
        }
        else
        {
            _baselineUnavailable = true;
            _openingDocumentNode = _originalDocumentNode?.DeepClone();
            _documentNode = _originalDocumentNode?.DeepClone();
            _patches = [];
            SelectFirstEntry();
            return;
        }

        _documentNode = _openingDocumentNode?.DeepClone();
        _changes.AddRange(_openingChanges);
        RefreshPatches();
        SelectFirstEntry();
    }

    private async Task DiscardStaleAndReloadAsync()
    {
        if (_operations.IsRetired || _reloadingSnapshot) return;
        _reloadingSnapshot = true;
        _reloadError = null;
        try
        {
            await _operations.RunAsync(async token =>
            {
                token.ThrowIfCancellationRequested();
                var result = await Facade.GetEditableScopeSnapshotAsync(ActiveDefinition.DefinitionKey, ActiveNode.RelativePath);
                if (_operations.IsRetired) return;
                if (result.IsFailure() || result.Data is not { } fresh)
                {
                    _reloadError = result.Message ?? L["Common:Errors:LoadFailed"].Value;
                    return;
                }

                StateStore.UndoScope(ActiveDefinition.DefinitionKey, ActiveNode.RelativePath);
                _activeSnapshot = fresh;
                ResetSensitiveRevealState();
                InitializeDocumentFromState([]);
            });
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
        finally
        {
            if (!_operations.IsRetired) _reloadingSnapshot = false;
        }
    }

    private void InitializeEmptyFocusContainer()
    {
        if (_operations.IsRetired) return;
        EnsureNodeExists(_focusPath, _focusNode);
        TrackChange(_focusPath, _focusNode);
        SelectFirstEntry();
    }

    private void RevealPath(LogicalPath target)
    {
        if (_operations.IsRetired || !IsPrefix(ActiveNode.RelativePath, target)) return;
        ResetSensitiveRevealState();
        _mode = EditorMode.Visual;
        _showMobilePatch = false;
        _entryFilter = "All";
        _navigationStack.Clear();
        _focusNode = ActiveNode;
        _focusPath = ActiveNode.RelativePath;
        _revealedPath = target;
        SelectFirstEntry();

        while (CurrentEntries.FirstOrDefault(entry => IsPrefix(entry.Path, target)) is { } entry)
        {
            _collapsedEntries.Remove(entry.Path);
            SelectEntry(entry.SelectionKey);
            var nested = FindNestedCollection(ValueSchemaFor(entry), entry.Path, target);
            if (nested is not { } next) return;
            OpenNestedCollection(next.Path, next.Node);
        }
    }

    private static (ConfigurationNodeDefinition Node, LogicalPath Path)? FindNestedCollection(
        ConfigurationNodeDefinition owner, LogicalPath ownerPath, LogicalPath target)
    {
        foreach (var child in owner.Children)
        {
            var path = ownerPath.Append(new PropertySegment(child.Name));
            if (!IsPrefix(path, target)) continue;
            if (IsNestedCollection(child)) return (child, path);
            if (child.NodeKind == ConfigurationNodeKind.Object) return FindNestedCollection(child, path, target);
        }

        return null;
    }

    private static bool IsNestedCollection(ConfigurationNodeDefinition node) =>
        node.NodeKind is ConfigurationNodeKind.Dictionary or ConfigurationNodeKind.List && !node.IsScalarCollection();

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_operations.IsRetired || _mode != EditorMode.Visual || string.IsNullOrWhiteSpace(_pendingScrollEntryKey)) return;
        var entryKey = _pendingScrollEntryKey;
        _pendingScrollEntryKey = null;
        try
        {
            await _operations.RunAsync(async token =>
            {
                ConfigurationScrollInteropSession? session = null;
                ConfigurationScrollSelection? selection = null;
                if (!_operations.TryApply(() =>
                    {
                        session = _scrollInteropSession ??= new ConfigurationScrollInteropSession(JSRuntime);
                        _scrollObserver ??= DotNetObjectReference.Create(this);
                        selection = new ConfigurationScrollSelection(_domId, _focusPath.ToCanonicalString(), _scrollObserver);
                    })) return;
                token.ThrowIfCancellationRequested();
                var scrollEntry = CurrentEntries.FirstOrDefault(item => string.Equals(item.SelectionKey, entryKey, StringComparison.Ordinal));
                var scrollDomKey = scrollEntry?.DomKey ?? entryKey;
                var targetField = _revealedPath is { } path && SelectedEntry is { } entry && IsPrefix(entry.Path, path)
                    ? FieldElementId(path) : null;
                await session!.ScrollIntoViewAsync(EntryElementId(scrollDomKey), targetField, selection);
            });
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
    }

    /// <summary>Synchronizes the active entry after an operator scrolls the currently displayed collection.</summary>
    [JSInvokable]
    public Task OnEntryScrolled(string frame, string entryKey) => InvokeAsync(() =>
    {
        if (_operations.IsRetired || _mode != EditorMode.Visual || _singleFocus
            || !string.Equals(_focusPath.ToCanonicalString(), frame, StringComparison.Ordinal))
            return;

        var matched = FilteredEntries.FirstOrDefault(entry =>
            string.Equals(entry.DomKey, entryKey, StringComparison.Ordinal)
            || string.Equals(entry.SelectionKey, entryKey, StringComparison.Ordinal));
        if (matched is null || string.Equals(_selectedEntryKey, matched.SelectionKey, StringComparison.Ordinal))
            return;

        _selectedEntryKey = matched.SelectionKey;
        _revealedPath = null;
        StateHasChanged();
    });

    private void SetMode(EditorMode mode)
    {
        if (_operations.IsRetired) return;
        _mode = mode;
        if (mode == EditorMode.Visual) _pendingScrollEntryKey = _selectedEntryKey;
    }

    private ConfigurationNodeDefinition ValueSchemaFor(CollectionEntry entry) => _focusNode.NodeKind switch
    {
        ConfigurationNodeKind.Dictionary => _focusNode.DictionaryTemplate!.ValueTemplate,
        ConfigurationNodeKind.List => _focusNode.ListTemplate!.ItemTemplate,
        _ => _focusNode
    };

    private IReadOnlyList<string> ChildEntryLabels(ConfigurationNodeDefinition child, LogicalPath path)
    {
        var hideIdentity = IsIdentitySensitive(child, path) && !_revealSensitive;
        return ReadNode(path) switch
        {
            JsonObject dictionary => hideIdentity
                ? Enumerable.Range(1, dictionary.Count).Select(i => L["Sensitive:EntryFallback", i].Value).ToArray()
                : dictionary.Select(item => item.Key).ToArray(),
            JsonArray list => hideIdentity
                ? Enumerable.Range(1, list.Count).Select(i => L["Sensitive:EntryFallback", i].Value).ToArray()
                : list.Select((item, index) => child.ListTemplate?.ItemKeyPropertyName is { } key
                    ? ReadObjectPropertyText(item, key) ?? index.ToString(CultureInfo.InvariantCulture)
                    : index.ToString(CultureInfo.InvariantCulture)).ToArray(),
            _ => []
        };
    }

    private ConfigurationUnifiedVersionJsonDisplayPair JsonComparison()
    {
        var isAncestorSensitive = !ActiveNode.IsSensitive
                                  && ConfigurationUiSensitivity.IsSensitivePath(ActiveDefinition.Root, ActiveNode.RelativePath);
        return ConfigurationJsonDisplayFormatter.Compare(
            _originalDocumentNode?.ToJsonString() ?? "null",
            _documentNode?.ToJsonString() ?? "null",
            ActiveNode,
            L,
            revealSensitive: _revealSensitive,
            revealDrifted: false,
            isAncestorSensitive: isAncestorSensitive);
    }

    private bool IsPatchValueMasked(ConfigurationComplexDraftPatch patch) =>
        ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(ActiveDefinition.Root, patch.Path) && !_revealSensitive;

    private string PatchValue(ConfigurationComplexDraftPatch patch, ConfigurationDraftValue value)
    {
        var isSensitive = ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(ActiveDefinition.Root, patch.Path);
        if (value.Json is null) return "null";

        if (isSensitive && !_revealSensitive)
        {
            if (!ConfigurationUiSensitivity.HasNonEmptyJson(value.Json))
            {
                return DisplayJson(value.Json, patch.Schema, revealSensitive: true);
            }

            if (patch.Schema.NodeKind == ConfigurationNodeKind.Scalar
                || ConfigurationUiSensitivity.IsSensitivePath(ActiveDefinition.Root, patch.Path))
            {
                return ConfigurationUiSensitivity.MASK_TEXT;
            }
        }

        if (patch.Before.Exists != patch.After.Exists && !IsEntryPathMasked(patch.Path))
        {
            if (patch.Path.Segments.LastOrDefault() is DictionaryKeySegment key) return $"{{ {key.Key} }}";
            if (patch.Path.Segments.LastOrDefault() is ListItemKeySegment item) return $"#{item.ItemKey}";
        }

        return DisplayJson(value.Json, patch.Schema, revealSensitive: _revealSensitive);
    }

    private bool IsIdentitySensitive(ConfigurationNodeDefinition node, LogicalPath path)
    {
        return ConfigurationUiSensitivity.IsSensitivePath(ActiveDefinition.Root, path)
               || ConfigurationUiSensitivity.IsListItemKeySensitive(node);
    }

    private bool IsEntryPathMasked(LogicalPath path)
    {
        if (_revealSensitive)
        {
            return false;
        }

        var current = ActiveDefinition.Root;
        var currentPath = LogicalPath.Root;
        var inheritedSensitive = current.IsSensitive;
        foreach (var segment in path.Segments)
        {
            if ((segment is DictionaryKeySegment or ListItemKeySegment)
                && (inheritedSensitive || ConfigurationUiSensitivity.IsListItemKeySensitive(current)))
            {
                return true;
            }

            current = ConfigurationUiSensitivity.ResolveChild(current, segment);
            currentPath = currentPath.Append(segment);
            if (current is null)
            {
                return inheritedSensitive;
            }

            if (current.IsSensitive)
            {
                inheritedSensitive = true;
            }
        }

        return false;
    }

    private string FormatPathForDisplay(LogicalPath path)
    {
        if (!IsEntryPathMasked(path))
        {
            return path.ToCanonicalString();
        }

        var current = ActiveDefinition.Root;
        var inheritedSensitive = current.IsSensitive;
        var maskedSegments = new List<ConfigurationPathSegment>(path.Segments.Count);
        foreach (var segment in path.Segments)
        {
            var maskSegment = (segment is DictionaryKeySegment or ListItemKeySegment)
                              && (inheritedSensitive || (current is not null && ConfigurationUiSensitivity.IsListItemKeySensitive(current)));
            maskedSegments.Add(maskSegment
                ? segment switch
                {
                    DictionaryKeySegment => new DictionaryKeySegment(ConfigurationUiSensitivity.MASK_TEXT),
                    ListItemKeySegment => new ListItemKeySegment(ConfigurationUiSensitivity.MASK_TEXT),
                    _ => segment
                }
                : segment);
            current = current is null ? null : ConfigurationUiSensitivity.ResolveChild(current, segment);
            if (current?.IsSensitive is true)
            {
                inheritedSensitive = true;
            }
        }

        return new LogicalPath(maskedSegments).ToCanonicalString();
    }

    private string FieldElementId(LogicalPath path) =>
        $"configuration-complex-field-{_domId}-{Convert.ToHexString(Encoding.UTF8.GetBytes(path.ToCanonicalString()))}";

    private readonly string _domId = Guid.NewGuid().ToString("N");

    private string EntryElementId(string selectionKey)
    {
        var identity = $"{_focusPath.ToCanonicalString()}::{selectionKey}";
        return $"configuration-entry-editor-{_domId}-{Convert.ToHexString(Encoding.UTF8.GetBytes(identity))}";
    }

    private JsonNode? ParseInitialDocument()
    {
        var source = ActiveEffectiveValue?.SnapshotValue?.Json ?? ActiveEffectiveValue?.DisplayValue;
        if (source is null)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(source);
        }
        catch (JsonException)
        {
            return DefaultJsonFor(ActiveNode);
        }
    }

    private string ResolveInstanceKey(JsonNode? node, string fallbackPrefix)
    {
        if (node is null)
        {
            return $"{_focusPath.ToCanonicalString()}::{fallbackPrefix}";
        }

        var box = _entryInstanceIds.GetValue(node, _ => new StrongBox<int>(_nextEntryInstanceId++));
        return $"{_focusPath.ToCanonicalString()}::node:{box.Value}";
    }

    private IReadOnlyList<CollectionEntry> BuildEntries()
    {
        var focusValue = ReadNode(_focusPath);
        return _focusNode.NodeKind switch
        {
            ConfigurationNodeKind.Object when focusValue is not null =>
            [
                new CollectionEntry(
                    ResolveInstanceKey(focusValue, _focusNode.Name),
                    ResolveInstanceKey(focusValue, _focusNode.Name),
                    _focusNode.Name,
                    DisplayName(_focusNode),
                    _focusPath.ToCanonicalString(),
                    _focusPath,
                    _focusNode.Name == _selectedEntryKey)
            ],
            ConfigurationNodeKind.Dictionary when focusValue is JsonObject jsonObject => jsonObject
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select((pair, index) => BuildDictionaryEntry(index, pair.Key, pair.Value))
                .ToArray(),
            ConfigurationNodeKind.List when focusValue is JsonArray jsonArray => jsonArray
                .Select((item, index) => BuildListEntry(index, item))
                .ToArray(),
            _ => []
        };
    }

    private CollectionEntry BuildDictionaryEntry(int index, string key, JsonNode? value)
    {
        var path = _focusPath.Append(new DictionaryKeySegment(key));
        var maskIdentity = IsIdentitySensitive(_focusNode, _focusPath) && !_revealSensitive;
        var title = maskIdentity
            ? L["Sensitive:EntryFallback", index + 1].Value
            : ReadPreferredTitle(value, _focusNode.DictionaryTemplate?.ValueTemplate, key, index);
        var subtitle = maskIdentity || string.Equals(title, key, StringComparison.Ordinal) ? string.Empty : key;
        var instanceKey = ResolveInstanceKey(value, $"dict:{index}");
        var domKey = IsIdentitySensitive(_focusNode, _focusPath) ? instanceKey : key;
        return new CollectionEntry(
            instanceKey,
            domKey,
            key,
            title,
            subtitle,
            path,
            string.Equals(_selectedEntryKey, key, StringComparison.Ordinal));
    }

    private CollectionEntry BuildListEntry(int index, JsonNode? value)
    {
        var keyPropertyName = _focusNode.ListTemplate?.ItemKeyPropertyName;
        var itemKey = !string.IsNullOrWhiteSpace(keyPropertyName)
            ? ReadObjectPropertyText(value, keyPropertyName!)
            : null;
        var selectionKey = string.IsNullOrWhiteSpace(itemKey) ? index.ToString(CultureInfo.InvariantCulture) : itemKey!;
        var path = string.IsNullOrWhiteSpace(itemKey)
            ? _focusPath.Append(new ListIndexSegment(index))
            : _focusPath.Append(new ListItemKeySegment(itemKey!));
        var maskIdentity = IsIdentitySensitive(_focusNode, _focusPath) && !_revealSensitive;
        var title = maskIdentity
            ? L["Sensitive:EntryFallback", index + 1].Value
            : ReadPreferredTitle(value, _focusNode.ListTemplate?.ItemTemplate, selectionKey, index);
        var subtitle = maskIdentity
            ? string.Empty
            : string.IsNullOrWhiteSpace(itemKey)
                ? L["Dialogs:ComplexEditor:IndexSubtitle", index].Value
                : $"#{itemKey}";

        var instanceKey = ResolveInstanceKey(value, $"list:{index}");
        var domKey = IsIdentitySensitive(_focusNode, _focusPath) ? instanceKey : selectionKey;
        return new CollectionEntry(
            instanceKey,
            domKey,
            selectionKey,
            title,
            subtitle,
            path,
            string.Equals(_selectedEntryKey, selectionKey, StringComparison.Ordinal));
    }

    private void SelectEntry(string key)
    {
        if (_operations.IsRetired) return;
        if (!string.Equals(_selectedEntryKey, key, StringComparison.Ordinal))
        {
            ResetSensitiveRevealState();
        }

        _selectedEntryKey = key;
        _pendingScrollEntryKey = key;
    }

    private void SelectFirstEntry()
    {
        _selectedEntryKey = CurrentEntries.FirstOrDefault()?.SelectionKey;
        _pendingScrollEntryKey = _selectedEntryKey;
        _newEntryKey = string.Empty;
        _newEntryError = null;
    }

    private void AddEntry()
    {
        if (_operations.IsRetired) return;
        _newEntryError = null;
        var key = _newEntryKey.Trim();
        if (RequiresNewEntryKey && string.IsNullOrWhiteSpace(key))
        {
            _newEntryError = L["Dialogs:ComplexEditor:Errors:KeyRequired"];
            return;
        }

        if (_focusNode.NodeKind == ConfigurationNodeKind.Dictionary)
        {
            AddDictionaryEntry(key);
            return;
        }

        if (_focusNode.NodeKind == ConfigurationNodeKind.List)
        {
            AddListEntry(key);
        }
    }

    private void AddDictionaryEntry(string key)
    {
        if (_focusNode.DictionaryTemplate?.DisallowColonInKey is true && key.Contains(':', StringComparison.Ordinal))
        {
            _newEntryError = L["Dialogs:ComplexEditor:Errors:ColonNotAllowed"];
            return;
        }

        var wasNull = ReadNode(_focusPath) is null;
        EnsureNodeExists(_focusPath, _focusNode);
        var dictionary = ReadNode(_focusPath) as JsonObject;
        if (dictionary is null)
        {
            _newEntryError = L["Dialogs:ComplexEditor:Errors:InvalidCollection"];
            return;
        }

        if (dictionary.ContainsKey(key))
        {
            _newEntryError = L["Dialogs:ComplexEditor:Errors:DuplicateKey"];
            return;
        }

        var valueSchema = _focusNode.DictionaryTemplate!.ValueTemplate;
        var value = DefaultJsonFor(valueSchema);
        dictionary[key] = value;
        var path = _focusPath.Append(new DictionaryKeySegment(key));
        ResetSensitiveRevealState();
        _selectedEntryKey = key;
        _pendingScrollEntryKey = key;
        _newEntryKey = string.Empty;
        TrackChange(wasNull ? _focusPath : path, wasNull ? _focusNode : valueSchema);
    }

    private void AddListEntry(string key)
    {
        var wasNull = ReadNode(_focusPath) is null;
        EnsureNodeExists(_focusPath, _focusNode);
        var list = ReadNode(_focusPath) as JsonArray;
        if (list is null)
        {
            _newEntryError = L["Dialogs:ComplexEditor:Errors:InvalidCollection"];
            return;
        }

        var itemSchema = _focusNode.ListTemplate!.ItemTemplate;
        var item = DefaultJsonFor(itemSchema);
        LogicalPath path;
        string selectionKey;
        if (_focusNode.ListTemplate.SupportsPerItemMutation)
        {
            if (ListContainsKey(list, key))
            {
                _newEntryError = L["Dialogs:ComplexEditor:Errors:DuplicateKey"];
                return;
            }

            SetObjectProperty(item, _focusNode.ListTemplate.ItemKeyPropertyName!, JsonValue.Create(key));
            path = _focusPath.Append(new ListItemKeySegment(key));
            selectionKey = key;
        }
        else
        {
            path = _focusPath.Append(new ListIndexSegment(list.Count));
            selectionKey = list.Count.ToString(CultureInfo.InvariantCulture);
        }

        list.Add(item);
        ResetSensitiveRevealState();
        _selectedEntryKey = selectionKey;
        _pendingScrollEntryKey = selectionKey;
        _newEntryKey = string.Empty;
        TrackChange(wasNull ? _focusPath : path, wasNull ? _focusNode : itemSchema);
    }

    private void RemoveEntry(CollectionEntry entry)
    {
        if (_operations.IsRetired) return;
        if (_focusNode.NodeKind == ConfigurationNodeKind.Dictionary && ReadNode(_focusPath) is JsonObject dictionary)
        {
            if (!dictionary.Remove(entry.SelectionKey)) return;
        }
        else if (_focusNode.NodeKind == ConfigurationNodeKind.List && ReadNode(_focusPath) is JsonArray list)
        {
            var index = FindListEntryIndex(list, entry.SelectionKey);
            if (index < 0) return;
            list.RemoveAt(index);
        }
        else
        {
            return;
        }

        ResetSensitiveRevealState();
        RemoveErrorsInScope(entry.Path);
        TrackChange(entry.Path, ValueSchemaFor(entry));
        if (string.Equals(_selectedEntryKey, entry.SelectionKey, StringComparison.Ordinal) || SelectedEntry is null)
        {
            SelectFirstEntry();
        }
    }

    private void MoveListEntry(CollectionEntry entry, int direction)
    {
        if (_operations.IsRetired) return;
        if (_focusNode.NodeKind != ConfigurationNodeKind.List || ReadNode(_focusPath) is not JsonArray list)
        {
            return;
        }

        var index = FindListEntryIndex(list, entry.SelectionKey);
        var next = index + direction;
        if (index < 0 || next < 0 || next >= list.Count)
        {
            return;
        }

        var item = list[index];
        list.RemoveAt(index);
        list.Insert(next, item);
        ResetSensitiveRevealState();
        _selectedEntryKey = _focusNode.ListTemplate?.SupportsPerItemMutation is true
            ? entry.SelectionKey
            : next.ToString(CultureInfo.InvariantCulture);
        _pendingScrollEntryKey = _selectedEntryKey;
        TrackChange(_focusPath, _focusNode);
    }

    private void OpenNestedCollection(LogicalPath path, ConfigurationNodeDefinition child)
    {
        if (_operations.IsRetired) return;
        ResetSensitiveRevealState();
        var owner = CurrentEntries.FirstOrDefault(entry => IsPrefix(entry.Path, path));
        _navigationStack.Add(new FocusFrame(_focusNode, _focusPath, owner?.SelectionKey ?? _selectedEntryKey));
        _focusNode = child;
        _focusPath = path;
        _entryFilter = "All";
        SelectFirstEntry();
    }

    private void GoToFrame(int index)
    {
        if (_operations.IsRetired || index >= _navigationStack.Count) return;
        ResetSensitiveRevealState();
        var frame = _navigationStack[index];
        _navigationStack.RemoveRange(index, _navigationStack.Count - index);
        _focusNode = frame.Node;
        _focusPath = frame.Path;
        _entryFilter = "All";
        _revealedPath = null;
        SelectFirstEntry();
        if (frame.SelectedEntryKey is { } key) ActivateAnchor(key);
    }

    private static LogicalPath FieldPath(
        ConfigurationNodeDefinition field,
        LogicalPath ownerPath,
        ConfigurationNodeDefinition ownerSchema)
    {
        return ownerSchema.NodeKind == ConfigurationNodeKind.Scalar
            ? ownerPath
            : ownerPath.Append(new PropertySegment(field.Name));
    }

    private Task OnScalarFieldChanged(
        ConfigurationNodeDefinition field,
        LogicalPath ownerPath,
        ConfigurationNodeDefinition ownerSchema,
        ConfigurationScalarEditResult result)
    {
        if (_operations.IsRetired) return Task.CompletedTask;
        var path = FieldPath(field, ownerPath, ownerSchema);
        var displayValue = result.DisplayValue ?? string.Empty;
        var isSensitive = ConfigurationUiSensitivity.IsSensitivePath(ActiveDefinition.Root, path);
        if (!result.IsValid || result.StoredValue is null)
        {
            SetError(path, new ScalarValidationError(
                isSensitive ? L["State:Value:Sensitive"].Value : displayValue,
                result.ValidationError ?? L["State:Editor:InvalidPattern"]));
            return Task.CompletedTask;
        }

        ClearError(path);
        SetFieldValue(field, ownerPath, ownerSchema, JsonNode.Parse(result.StoredValue.Json));
        return Task.CompletedTask;
    }

    private Task OnScalarCollectionChanged(
        ConfigurationNodeDefinition collection,
        LogicalPath path,
        ConfigurationScalarCollectionEditResult result)
    {
        if (_operations.IsRetired) return Task.CompletedTask;
        var isSensitive = ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(ActiveDefinition.Root, path);
        if (!result.IsValid || result.StoredValue is null)
        {
            SetError(path, new ScalarValidationError(
                isSensitive
                    ? L["State:Value:Sensitive"].Value
                    : result.InvalidDisplayValue ?? result.DisplayValue ?? string.Empty,
                result.ValidationError ?? L["State:Editor:InvalidPattern"]));
            return Task.CompletedTask;
        }

        ClearError(path);
        SetCollectionValue(collection, path, JsonNode.Parse(result.StoredValue.Json));
        return Task.CompletedTask;
    }

    private void SetFieldValue(
        ConfigurationNodeDefinition field,
        LogicalPath ownerPath,
        ConfigurationNodeDefinition ownerSchema,
        JsonNode? value)
    {
        var path = FieldPath(field, ownerPath, ownerSchema);
        SetNodeValue(path, value);
        TrackChange(path, field);
    }

    private void SetCollectionValue(ConfigurationNodeDefinition collection, LogicalPath path, JsonNode? value)
    {
        SetNodeValue(path, value);
        TrackChange(path, collection);
    }

    private void SetNodeValue(LogicalPath path, JsonNode? value)
    {
        var parentPath = new LogicalPath(path.Segments.Take(path.Depth - 1).ToArray());
        EnsureNodeExists(parentPath, ResolveSchemaForPath(parentPath));
        var parent = ReadNode(parentPath);
        var segment = path.Segments[^1];
        switch (parent)
        {
            case JsonObject jsonObject when segment is PropertySegment property:
                jsonObject[property.Name] = value;
                break;
            case JsonObject jsonObject when segment is DictionaryKeySegment dictionaryKey:
                jsonObject[dictionaryKey.Key] = value;
                break;
            case JsonArray jsonArray when segment is ListIndexSegment listIndex && listIndex.Index >= 0 && listIndex.Index < jsonArray.Count:
                jsonArray[listIndex.Index] = value;
                break;
            case JsonArray jsonArray when segment is ListItemKeySegment itemKey:
                var index = FindListEntryIndex(jsonArray, itemKey.ItemKey);
                if (index >= 0)
                {
                    jsonArray[index] = value;
                }
                break;
        }
    }

    private void TrackChange(LogicalPath editedPath, ConfigurationNodeDefinition editedSchema)
    {
        var path = editedPath;
        var schema = editedSchema;
        for (var index = ActiveNode.RelativePath.Depth; index < path.Depth; index++)
        {
            var segment = path.Segments[index];
            var replaceList = segment is ListIndexSegment;
            if (segment is ListItemKeySegment && index + 1 < path.Depth)
            {
                var itemPath = new LogicalPath(path.Segments.Take(index + 1).ToArray());
                replaceList = !ConfigurationComplexDraftDiff.Read(_documentNode, ActiveNode, itemPath).Exists;
            }
            if (!replaceList) continue;
            path = new LogicalPath(path.Segments.Take(index).ToArray());
            schema = ResolveSchemaForPath(path) ?? editedSchema;
            break;
        }

        if (_originalDocumentNode is null && path.Depth > ActiveNode.RelativePath.Depth)
        {
            path = ActiveNode.RelativePath;
            schema = ActiveNode;
        }

        var editedScope = path;
        var covering = _changes.FirstOrDefault(change => change.MutationKind == ConfigurationMutationKind.Set
                                                         && IsStrictAncestor(change.LogicalPath, editedScope));
        if (covering is not null)
        {
            path = covering.LogicalPath;
            schema = ResolveSchemaForPath(path) ?? schema;
        }

        var existing = covering ?? _changes.FirstOrDefault(change => change.LogicalPath.Equals(path));
        _changes.RemoveAll(change => change.LogicalPath.Equals(path) || IsPrefix(editedScope, change.LogicalPath));

        var before = ConfigurationComplexDraftDiff.Read(_originalDocumentNode, ActiveNode, path);
        var after = ConfigurationComplexDraftDiff.Read(_documentNode, ActiveNode, path);
        if (!before.Matches(after))
        {
            var built = BuildPendingChange(path, schema, before, after, existing);
            if (built is not null)
            {
                _changes.Add(built);
            }
        }

        RefreshPatches();
    }

    private PendingChange? BuildPendingChange(
        LogicalPath path,
        ConfigurationNodeDefinition schema,
        ConfigurationDraftValue before,
        ConfigurationDraftValue after,
        PendingChange? existing)
    {
        ConfigurationSourceDescriptor? targetSource;
        string? expectedSourceRevision;
        if (_activeSnapshot is not null)
        {
            var ownership = ConfigurationContainerSourceOwnership.Resolve(_activeSnapshot, path);
            if (!ownership.CanWrite)
            {
                return null;
            }

            targetSource = ownership.WritableTargetSource;
            expectedSourceRevision = ConfigurationContainerSourceOwnership.ResolveExpectedSourceRevision(_activeSnapshot, targetSource);
        }
        else
        {
            targetSource = ActiveEffectiveValue?.EffectiveSource;
            expectedSourceRevision = existing?.ExpectedSourceRevision;
        }

        var isSensitive = ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(ActiveDefinition.Root, path);
        var details = (existing ?? new PendingChange
        {
            DefinitionKey = ActiveDefinition.DefinitionKey,
            DefinitionDisplayName = ActiveDefinition.DisplayName,
            LogicalPath = path,
            NodeDisplayName = DisplayName(schema),
            NewValue = ConfigurationStoredValue.Null,
            ExpectedSchemaVersion = ActiveDefinition.SchemaVersion,
            ExpectedSchemaHash = ActiveDefinition.SchemaHash,
            IsSensitive = isSensitive,
            NodeKind = schema.NodeKind,
            ValueKind = schema.ValueKind,
            ReloadBehavior = EffectiveReloadBehaviorFor(schema)
        }).WithTarget(ActiveDefinition, targetSource, _valueVersion, expectedSourceRevision);

        return details with
        {
            MutationKind = after.Exists ? ConfigurationMutationKind.Set : ConfigurationMutationKind.Remove,
            OriginalValue = before.Exists ? ToStoredValue(before.Json, schema) : null,
            OriginalDisplayValue = before.Exists ? DisplayJson(before.Json, schema, revealSensitive: false) : null,
            NewValue = after.Exists ? ToStoredValue(after.Json, schema) : ConfigurationStoredValue.Null,
            NewDisplayValue = after.Exists ? DisplayJson(after.Json, schema, revealSensitive: false) : L["Mutation:Kinds:Remove"],
            IsSensitive = isSensitive
        };
    }

    private void RefreshPatches()
    {
        _patches = ConfigurationComplexDraftDiff.Compare(ActiveNode, _originalDocumentNode, _documentNode);
        _ownershipErrors.Clear();
        if (_activeSnapshot is null)
        {
            return;
        }

        foreach (var path in _patches.Select(static patch => patch.Path).Concat(_changes.Select(static change => change.LogicalPath)).Distinct())
        {
            var ownership = ConfigurationContainerSourceOwnership.Resolve(_activeSnapshot, path);
            if (ownership.Kind == ConfigurationWriteOwnershipKind.ReadOnly && ownership.Source is { } readOnlySource)
            {
                _ownershipErrors[path] = L["ImportExport:Diagnostics:ReadOnlySource",
                    readOnlySource.DisplayName,
                    readOnlySource.ReadOnlyReason ?? L["Sources:ReadOnly"]].Value;
            }
            else if (ownership.Kind == ConfigurationWriteOwnershipKind.Mixed)
            {
                _ownershipErrors[path] = L["ImportExport:Diagnostics:MixedSources", ownership.DescribeSources()].Value;
            }
        }
    }

    private void ResetVisualChanges()
    {
        if (_operations.IsRetired) return;
        ResetSensitiveRevealState();
        _documentNode = _openingDocumentNode?.DeepClone();
        _changes.Clear();
        _changes.AddRange(_openingChanges);
        RefreshPatches();
        _validationErrors.Clear();
        _navigationStack.Clear();
        _collapsedEntries.Clear();
        _entryFilter = "All";
        _revealedPath = null;
        _focusNode = ActiveNode;
        _focusPath = ActiveNode.RelativePath;
        SelectFirstEntry();
    }

    private void SwitchToJson()
    {
        if (_operations.IsRetired || _baselineDrifted || _baselineUnavailable || _validationErrors.Count > 0 || _ownershipErrors.Count > 0) return;
        MudDialog.Close(DialogResult.Ok(new ConfigurationComplexEditorResult(true, _changes.ToArray(), _activeSnapshot)));
    }

    private void Apply()
    {
        if (!CanStage)
        {
            return;
        }

        MudDialog.Close(DialogResult.Ok(new ConfigurationComplexEditorResult(false, _changes.ToArray(), _activeSnapshot)));
    }

    private void Cancel()
    {
        if (_operations.IsRetired) return;
        MudDialog.Cancel();
    }

    /// <summary>Stops late scrolling and joins both admitted work and JavaScript-session retirement.</summary>
    public ValueTask DisposeAsync()
    {
        TaskCompletionSource completion;
        lock (_retirementGate)
        {
            if (_retirement is not null) return new(_retirement.Task);
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _retirement = completion;
        }
        _ = RetireCoreAsync(completion);
        return new(completion.Task);
    }

    private async Task RetireCoreAsync(TaskCompletionSource completion)
    {
        var failures = new List<Exception>();
        var work = _operations.RetireAsync().AsTask();
        var session = Interlocked.Exchange(ref _scrollInteropSession, null);
        Task? interop = null;
        try { if (session is not null) interop = session.DisposeAsync().AsTask(); }
        catch (Exception exception) { failures.Add(exception); }
        try { await work; }
        catch (Exception exception) { failures.Add(exception); }
        try { if (interop is not null) await interop; }
        catch (Exception exception) { failures.Add(exception); }
        _scrollObserver?.Dispose();
        if (failures.Count == 0) completion.TrySetResult();
        else completion.TrySetException(new AggregateException("Configuration collection editor retirement failed.", failures));
    }

    private ConfigurationValidationIssue? ValidationIssueFor(ConfigurationNodeDefinition field, LogicalPath path)
    {
        return _validationErrors.TryGetValue(path.ToCanonicalString(), out var error)
            ? new ConfigurationValidationIssue
            {
                DefinitionKey = ActiveDefinition.DefinitionKey,
                DefinitionDisplayName = ActiveDefinition.DisplayName,
                LogicalPath = path,
                NodeDisplayName = DisplayName(field),
                InvalidDisplayValue = error.DisplayValue,
                ValidationError = error.Message,
                IsSensitive = ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(ActiveDefinition.Root, path),
                ValidationRules = ValidationRulesFor(field)
            }
            : Issues.FirstOrDefault(i => i.LogicalPath.Equals(path) || i.LogicalPaths.Contains(path));
    }

    private static bool ScalarEditorShowsInlineError(ConfigurationNodeDefinition field)
    {
        return field.ValueKind == ConfigurationValueKind.TimeSpan;
    }

    private string? OriginalField(LogicalPath path, ConfigurationNodeDefinition node) =>
        ReadScalarDisplayValue(ReadOriginalNode(path), node);

    private bool IsFieldModified(LogicalPath path)
    {
        return _changes.Any(change => change.LogicalPath.Equals(path)) || IsValueModified(path);
    }

    private bool IsValueModified(LogicalPath path)
    {
        return !JsonNode.DeepEquals(ReadOriginalNode(path), ReadNode(path));
    }

    private ConfigurationNodeDefinition ScalarEditorNode(ConfigurationNodeDefinition field, LogicalPath path)
    {
        return field.RelativePath.Equals(path)
            ? field
            : field with
            {
                RelativePath = path,
                ConfigurationPath = null
            };
    }

    private ConfigurationEffectiveValue ScalarEditorEffectiveValue(ConfigurationNodeDefinition field, LogicalPath path)
    {
        return new ConfigurationEffectiveValue
        {
            DefinitionKey = ActiveDefinition.DefinitionKey,
            LogicalPath = path,
            ConfigurationPath = field.ConfigurationPath,
            DisplayValue = ReadScalarDisplayValue(ReadNode(path), field),
            IsSensitive = ConfigurationUiSensitivity.IsSensitivePath(ActiveDefinition.Root, path),
            Version = _valueVersion,
            EffectiveSource = ActiveEffectiveValue?.EffectiveSource
        };
    }

    private ConfigurationNodeDefinition ScalarCollectionEditorNode(ConfigurationNodeDefinition collection, LogicalPath path)
    {
        return collection.RelativePath.Equals(path)
            ? collection
            : collection with
            {
                RelativePath = path,
                ConfigurationPath = null
            };
    }

    private ConfigurationEffectiveValue ScalarCollectionEffectiveValue(ConfigurationNodeDefinition collection, LogicalPath path)
    {
        var value = ReadNode(path) ?? DefaultJsonFor(collection);
        var json = value.ToJsonString();
        return new ConfigurationEffectiveValue
        {
            DefinitionKey = ActiveDefinition.DefinitionKey,
            LogicalPath = path,
            ConfigurationPath = collection.ConfigurationPath,
            SnapshotValue = ConfigurationStoredValue.FromJson(json),
            DisplayValue = json,
            IsSensitive = ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(ActiveDefinition.Root, path),
            Version = _valueVersion,
            EffectiveSource = ActiveEffectiveValue?.EffectiveSource
        };
    }

    private PendingChange? ScalarCollectionPendingChange(ConfigurationNodeDefinition collection, LogicalPath path)
    {
        var exactChange = _changes.FirstOrDefault(change => change.LogicalPath.Equals(path));
        if (exactChange is not null)
        {
            return exactChange;
        }

        if (!IsFieldModified(path))
        {
            return null;
        }

        return BuildPendingChange(path, collection,
            ConfigurationComplexDraftDiff.Read(_originalDocumentNode, ActiveNode, path),
            ConfigurationComplexDraftDiff.Read(_documentNode, ActiveNode, path), existing: null);
    }

    private void SetError(LogicalPath path, ScalarValidationError error)
    {
        _validationErrors[path.ToCanonicalString()] = error;
    }

    private void ClearError(LogicalPath path)
    {
        _validationErrors.Remove(path.ToCanonicalString());
    }

    private void RemoveErrorsInScope(LogicalPath path)
    {
        var keys = _validationErrors.Keys
            .Where(key => IsPrefix(path, LogicalPath.Parse(key)))
            .ToArray();
        foreach (var key in keys)
        {
            _validationErrors.Remove(key);
        }
    }

    private JsonNode? ReadNode(LogicalPath path) =>
        ConfigurationComplexDraftDiff.Read(_documentNode, ActiveNode, path).Json;

    private JsonNode? ReadOriginalNode(LogicalPath path) =>
        ConfigurationComplexDraftDiff.Read(_originalDocumentNode, ActiveNode, path).Json;

    private IEnumerable<ConfigurationPathSegment> RelativeSegments(LogicalPath path) =>
        path.Segments.Skip(ActiveNode.RelativePath.Depth);

    private ConfigurationNodeDefinition? ResolveSchemaForPath(LogicalPath path)
    {
        ConfigurationNodeDefinition? currentSchema = ActiveNode;
        foreach (var segment in RelativeSegments(path))
        {
            currentSchema = ConfigurationUiSensitivity.ResolveChild(currentSchema, segment);
            if (currentSchema is null) break;
        }

        return currentSchema;
    }

    private void EnsureNodeExists(LogicalPath path, ConfigurationNodeDefinition? schema)
    {
        if (ReadNode(path) is not null)
        {
            return;
        }

        if (schema is null)
        {
            return;
        }

        if (path.Equals(ActiveNode.RelativePath))
        {
            _documentNode = DefaultJsonFor(schema);
            return;
        }

        if (path.Depth < ActiveNode.RelativePath.Depth)
        {
            return;
        }

        var parentPath = new LogicalPath(path.Segments.Take(path.Depth - 1).ToArray());
        EnsureNodeExists(parentPath, ResolveSchemaForPath(parentPath));

        var parent = ReadNode(parentPath);
        switch (parent)
        {
            case JsonObject parentObject when path.Segments[^1] is PropertySegment property:
                parentObject[property.Name] = DefaultJsonFor(schema);
                break;
            case JsonObject parentObject when path.Segments[^1] is DictionaryKeySegment dictionaryKey:
                parentObject[dictionaryKey.Key] = DefaultJsonFor(schema);
                break;
        }
    }

    private static JsonNode DefaultJsonFor(ConfigurationNodeDefinition schema)
    {
        return schema.NodeKind switch
        {
            ConfigurationNodeKind.Object => DefaultObjectFor(schema),
            ConfigurationNodeKind.Dictionary => new JsonObject(),
            ConfigurationNodeKind.List => new JsonArray(),
            ConfigurationNodeKind.Scalar => DefaultScalarFor(schema),
            _ => JsonValue.Create(string.Empty)
        };
    }

    private static JsonNode DefaultObjectFor(ConfigurationNodeDefinition schema)
    {
        var jsonObject = new JsonObject();
        foreach (var child in schema.Children)
        {
            jsonObject[child.Name] = DefaultJsonFor(child);
        }

        return jsonObject;
    }

    private static JsonNode DefaultScalarFor(ConfigurationNodeDefinition schema)
    {
        return schema.ValueKind switch
        {
            ConfigurationValueKind.Boolean => JsonValue.Create(false),
            ConfigurationValueKind.Integer => JsonValue.Create(0),
            ConfigurationValueKind.Decimal or ConfigurationValueKind.Floating => JsonValue.Create(0m),
            _ => JsonValue.Create(string.Empty)
        };
    }

    private bool ListContainsKey(JsonArray list, string key)
    {
        return FindListEntryIndex(list, key) >= 0;
    }

    private int FindListEntryIndex(JsonArray list, string key)
    {
        var keyPropertyName = _focusNode.ListTemplate?.ItemKeyPropertyName;
        for (var index = 0; index < list.Count; index++)
        {
            if (string.IsNullOrWhiteSpace(keyPropertyName))
            {
                if (string.Equals(index.ToString(CultureInfo.InvariantCulture), key, StringComparison.Ordinal))
                {
                    return index;
                }

                continue;
            }

            if (string.Equals(ReadObjectPropertyText(list[index], keyPropertyName), key, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private static string? ReadObjectPropertyText(JsonNode? node, string propertyName)
    {
        if (node is not JsonObject jsonObject || string.IsNullOrWhiteSpace(propertyName))
        {
            return null;
        }

        foreach (var pair in jsonObject)
        {
            if (string.Equals(pair.Key, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                return ReadScalarAsString(pair.Value);
            }
        }

        return null;
    }

    private string ReadPreferredTitle(JsonNode? node, ConfigurationNodeDefinition? itemSchema, string fallback, int index)
    {
        string? SafeTitleProperty(string propName)
        {
            if (string.IsNullOrWhiteSpace(propName)) return null;
            var child = itemSchema?.Children.FirstOrDefault(c => string.Equals(c.Name, propName, StringComparison.OrdinalIgnoreCase));
            if (child?.IsSensitive is true && !_revealSensitive) return null;
            return ReadObjectPropertyText(node, propName);
        }

        return SafeTitleProperty("DisplayName")
               ?? SafeTitleProperty("Name")
               ?? SafeTitleProperty(_focusNode.ListTemplate?.ItemKeyPropertyName ?? string.Empty)
               ?? (IsIdentitySensitive(_focusNode, _focusPath) && !_revealSensitive
                   ? L["Sensitive:EntryFallback", index + 1].Value
                   : fallback);
    }

    private static string? ReadScalarAsString(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.ValueKind switch
        {
            JsonValueKind.String => document.RootElement.GetString(),
            JsonValueKind.Number => document.RootElement.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => null,
            _ => document.RootElement.GetRawText()
        };
    }

    private static void SetObjectProperty(JsonNode node, string propertyName, JsonNode? value)
    {
        if (node is JsonObject jsonObject)
        {
            jsonObject[propertyName] = value;
        }
    }

    private static ConfigurationStoredValue ToStoredValue(JsonNode? node, ConfigurationNodeDefinition schema)
    {
        var normalized = ConfigurationRegexTextCodec.NormalizeJsonNode(schema, node);
        return ConfigurationStoredValue.FromJson(normalized?.ToJsonString() ?? "null");
    }

    private string DisplayJson(JsonNode? node, ConfigurationNodeDefinition schema, bool revealSensitive)
    {
        if (node is null)
        {
            return L["Value:States:Empty"];
        }

        if (schema.IsSensitive && !revealSensitive)
        {
            return ConfigurationUiSensitivity.HasNonEmptyJson(node)
                ? ConfigurationUiSensitivity.MASK_TEXT
                : L["Value:States:Empty"].Value;
        }

        return schema.NodeKind == ConfigurationNodeKind.Scalar
            ? ReadScalarDisplayValue(node, schema) ?? L["Value:States:Empty"]
            : ConfigurationJsonDisplayFormatter.Format(node, schema, ConfigurationUiSensitivity.MASK_TEXT, showSensitiveValues: revealSensitive);
    }

    private static string? ReadScalarDisplayValue(JsonNode? node, ConfigurationNodeDefinition schema)
    {
        var value = ReadScalarAsString(node);
        return value is null ? null : ConfigurationRegexTextCodec.NormalizeDisplayValue(schema, value);
    }

    private ConfigurationReloadBehavior EffectiveReloadBehaviorFor(ConfigurationNodeDefinition schema)
    {
        return schema.ResolveEffectiveReloadBehavior(ActiveDefinition);
    }

    private string DisplayName(ConfigurationNodeDefinition schema)
    {
        return string.IsNullOrWhiteSpace(schema.DisplayName) ? schema.Name : schema.DisplayName!;
    }

    private static IReadOnlyList<ConfigurationValidationRule> ValidationRulesFor(ConfigurationNodeDefinition schema)
    {
        return schema.ListTemplate?.ItemTemplate.ValidationRules
               ?? schema.DictionaryTemplate?.ValueTemplate.ValidationRules
               ?? schema.ValidationRules;
    }

    private static bool IsStrictAncestor(LogicalPath ancestor, LogicalPath path)
    {
        return ancestor.Depth < path.Depth && IsPrefix(ancestor, path);
    }

    private static bool IsPrefix(LogicalPath ancestor, LogicalPath path)
    {
        if (ancestor.Depth > path.Depth)
        {
            return false;
        }

        for (var index = 0; index < ancestor.Depth; index++)
        {
            if (!ancestor.Segments[index].Equals(path.Segments[index]))
            {
                return false;
            }
        }

        return true;
    }

    private enum EditorMode
    {
        Visual,
        Diff,
        Patch
    }

    private sealed record CollectionEntry(
        string InstanceKey,
        string DomKey,
        string SelectionKey,
        string Title,
        string Subtitle,
        LogicalPath Path,
        bool IsSelected);

    private sealed record FocusFrame(
        ConfigurationNodeDefinition Node,
        LogicalPath Path,
        string? SelectedEntryKey);

    private sealed record ScalarValidationError(string DisplayValue, string Message);
}

/// <summary>Returns scoped draft changes, whether the operator opened the JSON editor, and the active paired snapshot.</summary>
internal sealed record ConfigurationComplexEditorResult(
    bool EditJson,
    IReadOnlyList<PendingChange> Changes,
    ConfigurationEditableScopeSnapshot? Snapshot = null);
