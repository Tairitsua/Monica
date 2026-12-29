using Monica.UI.Hosting;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Monica.UI.Shared.Components.Dialogs;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Configuration.UI.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;

namespace Monica.Configuration.UI.Dialogs;

/// <summary>
/// Dialog backing logic for structured object, dictionary, and list configuration editing.
/// </summary>
/// <remarks>Inputs are captured when the native dialog opens. The result stages path mutations; it does not persist them
/// or establish complete aggregate validity. The dialog owns and drains only its scrolling and local draft.</remarks>
public partial class ComplexValueEditorDialog : IAsyncDisposable
{
    [CascadingParameter] private MoDialogSession Dialog { get; set; } = null!;
    [Inject] private IJSRuntime JSRuntime { get; set; } = null!;

    [Parameter, EditorRequired] public ConfigurationDefinitionState DefinitionState { get; set; } = null!;
    [Parameter, EditorRequired] public ConfigurationNodeDefinition Node { get; set; } = null!;
    [Parameter] public IReadOnlyList<PendingChange> PendingChanges { get; set; } = [];
    [Parameter] public LogicalPath? FocusPath { get; set; }
    [Parameter] public IReadOnlyList<ConfigurationValidationIssue> Issues { get; set; } = [];

    private ConfigurationDefinition ActiveDefinition => DefinitionState.Definition;
    private ConfigurationNodeDefinition ActiveNode => Node;
    private ConfigurationStoredValue? _originalValue;
    private bool _documentExists;
    private bool _openingExists;

    private string _entryFilter = "All";
    private string _entrySearch = string.Empty;
    private bool _singleFocus;
    private bool _showMobilePatch;
    private bool _revealSensitive;
    private int _revealResetEpoch;
    private LogicalPath? _revealedPath;
    private readonly HashSet<LogicalPath> _collapsedEntries = [];
    private readonly ConditionalWeakTable<JsonNode, StrongBox<int>> _entryInstanceIds = new();
    private int _nextEntryInstanceId = 1;

    private IReadOnlyList<CollectionEntry> FilteredEntries => CurrentEntries.Where(MatchesEntryFilter).ToArray();
    private bool AllCollapsed => FilteredEntries.All(entry => _collapsedEntries.Contains(entry.Path));
    private IReadOnlyList<ConfigurationComplexDraftPatch> _patches = [];

    private bool ScopeHasSensitiveNodes =>
        ConfigurationNodes.ContainsSensitiveValue(ConfigurationNodes.Resolve(ActiveDefinition.Root, ActiveNode.RelativePath));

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

    private bool MatchesEntryFilter(CollectionEntry entry) =>
        (_entrySearch.Length == 0 || entry.Title.Contains(_entrySearch, StringComparison.OrdinalIgnoreCase)
            || entry.Subtitle?.Contains(_entrySearch, StringComparison.OrdinalIgnoreCase) == true)
        && MatchesFacet(entry);

    private bool MatchesFacet(CollectionEntry entry) => _entryFilter switch
    {
        "Modified" => ChangesUnder(entry.Path) > 0,
        "Issues" => ErrorsUnder(entry.Path) > 0,
        _ => true
    };

    private int ChangesUnder(LogicalPath path) =>
        _patches.Count(patch => IsPrefix(path, patch.Path) || IsPrefix(patch.Path, path));

    private int ErrorsUnder(LogicalPath path) =>
        Issues.Count(issue => IsPrefix(path, issue.LogicalPath) || issue.LogicalPaths.Any(item => IsPrefix(path, item)))
        + _validationErrors.Keys.Count(issue => IsPrefix(path, LogicalPath.Parse(issue)));

    private void ApplyEntryFilter(string filter)
    {
        _entryFilter = filter;
        var visible = FilteredEntries;
        if (!visible.Any(entry => entry.IsSelected)) _selectedEntryKey = visible.FirstOrDefault()?.SelectionKey;
        _pendingScrollEntryKey = _selectedEntryKey;
    }

    private void SearchEntries(string? value)
    {
        _entrySearch = value ?? string.Empty;
        ApplyEntryFilter(_entryFilter);
    }

    private void ResetEntryFilter()
    {
        _entrySearch = string.Empty;
        ApplyEntryFilter("All");
    }

    private ConfigurationDraftValue ReadContainer(LogicalPath path) => path.Equals(ActiveNode.RelativePath)
        ? new(_documentExists, _documentNode)
        : ConfigurationComplexDraftDiff.Read(_documentNode, ActiveNode, path);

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
        if (!MatchesEntryFilter(entry)) ResetEntryFilter();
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


    private static string Pressed(bool value) => value ? "true" : "false";

    private readonly OperationLifetime _operations = new();
    private readonly object _retirementGate = new();
    private TaskCompletionSource? _retirement;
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

    private bool CanReset => _validationErrors.Count > 0 || _documentExists != _openingExists
        || !JsonNode.DeepEquals(_openingDocumentNode, _documentNode);

    private bool CanStage => !_operations.IsRetired && (_patches.Count > 0 || _openingChanges.Count > 0)
        && _validationErrors.Count == 0;

    protected override void OnInitialized()
    {
        if (!Dialog.TryRegisterRetirement(() => RetireAsync().AsTask())) return;
        _focusNode = ActiveNode;
        _focusPath = ActiveNode.RelativePath;
        _originalValue = ConfigurationNodes.ReadTarget(DefinitionState, ActiveNode.RelativePath);
        _originalDocumentNode = _originalValue is null ? null : JsonNode.Parse(_originalValue.Json);
        _openingChanges = PendingChanges.Where(change =>
            ConfigurationPendingValueDocumentBuilder.IsInScope(change, ActiveDefinition.DefinitionKey, ActiveNode.RelativePath)).ToArray();
        var opening = ConfigurationPendingValueDocumentBuilder.Apply(ActiveNode, ActiveDefinition.DefinitionKey, _originalValue?.Json, _openingChanges);
        _openingDocumentNode = opening.Json;
        _openingExists = opening.Exists;
        _documentNode = opening.Json?.DeepClone();
        _documentExists = opening.Exists;
        RefreshPatches();
        SelectFirstEntry();
        if (FocusPath is { } target) RevealPath(target);
    }

    private void InitializeEmptyFocusContainer()
    {
        if (_operations.IsRetired) return;
        EnsureNodeExists(_focusPath, _focusNode);
        RefreshPatches();
        SelectFirstEntry();
    }

    private void RevealPath(LogicalPath target)
    {
        if (_operations.IsRetired || !IsPrefix(ActiveNode.RelativePath, target)) return;
        ResetSensitiveRevealState();
        _mode = EditorMode.Visual;
        _showMobilePatch = false;
        _entrySearch = string.Empty;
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

    private ConfigurationSnapshotJsonDisplayPair JsonComparison() =>
        ConfigurationJsonDisplayFormatter.Compare(
            _originalValue?.Json, _documentExists ? _documentNode?.ToJsonString() ?? "null" : null,
            ConfigurationNodes.Resolve(ActiveDefinition.Root, ActiveNode.RelativePath), L, revealSensitive: _revealSensitive);

    private bool IsPatchValueMasked(ConfigurationComplexDraftPatch patch) =>
        ConfigurationNodes.ContainsSensitiveValue(ConfigurationNodes.Resolve(ActiveDefinition.Root, patch.Path)) && !_revealSensitive;

    private string PatchValue(ConfigurationComplexDraftPatch patch, ConfigurationDraftValue value) =>
        !value.Exists ? L["Console:Diff:Absent"] : IsPatchValueMasked(patch) ? ConfigurationDisplayValue.Mask
            : DisplayJson(value.Json, patch.Schema, _revealSensitive);

    private bool IsIdentitySensitive(ConfigurationNodeDefinition node, LogicalPath path) =>
        ConfigurationNodes.Resolve(ActiveDefinition.Root, path)?.IsSensitive == true || node.IsSensitive || node.ListTemplate?.ItemTemplate.Children.Any(child =>
            child.IsSensitive && string.Equals(child.Name, node.ListTemplate.ItemKeyPropertyName, StringComparison.OrdinalIgnoreCase)) == true;

    private bool MaskIdentity(LogicalPath path)
    {
        if (_revealSensitive || !ScopeHasSensitiveNodes) return false;
        var schema = ActiveDefinition.Root;
        var prefix = LogicalPath.Root;
        foreach (var segment in path.Segments)
        {
            if (segment is DictionaryKeySegment or ListItemKeySegment && IsIdentitySensitive(schema, prefix))
                return true;
            if (ConfigurationNodes.Child(schema, segment) is not { } child) return false;
            schema = child;
            prefix = prefix.Append(segment);
        }
        return false;
    }

    private string FormatPathForDisplay(LogicalPath path) =>
        MaskIdentity(path) ? ConfigurationDisplayValue.Mask : path.ToCanonicalString();

    private string FieldElementId(LogicalPath path) =>
        $"configuration-complex-field-{_domId}-{Convert.ToHexString(Encoding.UTF8.GetBytes(path.ToCanonicalString()))}";

    private readonly string _domId = Guid.NewGuid().ToString("N");

    private string EntryElementId(string selectionKey)
    {
        var identity = $"{_focusPath.ToCanonicalString()}::{selectionKey}";
        return $"configuration-entry-editor-{_domId}-{Convert.ToHexString(Encoding.UTF8.GetBytes(identity))}";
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
        _entrySearch = string.Empty;
        _entryFilter = "All";
        _newEntryKey = string.Empty;
        RefreshPatches();
    }

    private void AddListEntry(string key)
    {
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
        _entrySearch = string.Empty;
        _entryFilter = "All";
        _newEntryKey = string.Empty;
        RefreshPatches();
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
        RefreshPatches();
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
        RefreshPatches();
    }

    private void OpenNestedCollection(LogicalPath path, ConfigurationNodeDefinition child)
    {
        if (_operations.IsRetired) return;
        ResetSensitiveRevealState();
        var owner = CurrentEntries.FirstOrDefault(entry => IsPrefix(entry.Path, path));
        _navigationStack.Add(new FocusFrame(_focusNode, _focusPath, owner?.SelectionKey ?? _selectedEntryKey));
        _focusNode = child;
        _focusPath = path;
        _entrySearch = string.Empty;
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
        _entrySearch = string.Empty;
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
        var isSensitive = field.IsSensitive;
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
        var isSensitive = ConfigurationNodes.ContainsSensitiveValue(collection);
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
        RefreshPatches();
    }

    private void SetCollectionValue(ConfigurationNodeDefinition collection, LogicalPath path, JsonNode? value)
    {
        SetNodeValue(path, value);
        RefreshPatches();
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

    private void RefreshPatches() =>
        _patches = ConfigurationComplexDraftDiff.Compare(ActiveNode,
            new ConfigurationDraftValue(_originalValue is not null, _originalDocumentNode),
            new ConfigurationDraftValue(_documentExists, _documentNode));

    private IReadOnlyList<PendingChange> Changes() => _patches.Select(patch =>
        ConfigurationJsonDraftService.FromPatch(DefinitionState, patch)).ToArray();

    private void ResetVisualChanges()
    {
        if (_operations.IsRetired) return;
        ResetSensitiveRevealState();
        _documentNode = _openingDocumentNode?.DeepClone();
        _documentExists = _openingExists;
        RefreshPatches();
        _validationErrors.Clear();
        _navigationStack.Clear();
        _collapsedEntries.Clear();
        _entrySearch = string.Empty;
        _entryFilter = "All";
        _revealedPath = null;
        _focusNode = ActiveNode;
        _focusPath = ActiveNode.RelativePath;
        SelectFirstEntry();
    }

    private void SwitchToJson()
    {
        if (_operations.IsRetired || _validationErrors.Count > 0) return;
        Dialog.Accept(new ConfigurationComplexEditorResult(true, Changes()));
    }

    private void Apply()
    {
        if (!CanStage)
        {
            return;
        }

        Dialog.Accept(new ConfigurationComplexEditorResult(false, Changes()));
    }

    private void Cancel()
    {
        if (_operations.IsRetired) return;
        Dialog.Cancel();
    }

    /// <summary>Stops late scrolling and joins both admitted work and JavaScript-session retirement.</summary>
    public ValueTask DisposeAsync() => RetireAsync();

    private ValueTask RetireAsync()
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

    private ConfigurationValidationIssue? ValidationIssueFor(ConfigurationNodeDefinition field, LogicalPath path) =>
        _validationErrors.TryGetValue(path.ToCanonicalString(), out var error)
            ? new ConfigurationValidationIssue
            {
                DefinitionKey = ActiveDefinition.DefinitionKey, LogicalPath = path,
                Code = ConfigurationValidationIssueCode.InvalidType, Message = error.Message
            }
            : Issues.FirstOrDefault(issue => issue.LogicalPath.Equals(path) || issue.LogicalPaths.Contains(path));

    private string? OriginalField(LogicalPath path, ConfigurationNodeDefinition node) =>
        ReadScalarDisplayValue(ReadOriginalNode(path), node);

    private bool IsFieldModified(LogicalPath path)
    {
        return IsValueModified(path);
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

    private ConfigurationStoredValue? ReadStoredValue(LogicalPath path)
    {
        var value = ConfigurationComplexDraftDiff.Read(_documentNode, ActiveNode, path);
        return value.Exists ? ConfigurationStoredValue.FromJson(value.Json?.ToJsonString() ?? "null") : null;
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

    private PendingChange? ScalarCollectionPendingChange(ConfigurationNodeDefinition collection, LogicalPath path)
    {
        if (!IsFieldModified(path)) return null;
        var patch = new ConfigurationComplexDraftPatch(path, collection,
            ConfigurationComplexDraftDiff.Read(_originalDocumentNode, ActiveNode, path),
            ConfigurationComplexDraftDiff.Read(_documentNode, ActiveNode, path));
        return ConfigurationJsonDraftService.FromPatch(DefinitionState, patch);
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
            currentSchema = currentSchema is null ? null : ConfigurationNodes.Child(currentSchema, segment);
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
            _documentExists = true;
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

    private static JsonNode DefaultObjectFor(ConfigurationNodeDefinition schema) => new JsonObject();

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
            return ConfigurationDisplayValue.Mask;
        }

        return schema.NodeKind == ConfigurationNodeKind.Scalar
            ? ReadScalarDisplayValue(node, schema) ?? L["Value:States:Empty"]
            : ConfigurationJsonDisplayFormatter.Format(node, schema, ConfigurationDisplayValue.Mask, showSensitiveValues: revealSensitive);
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

/// <summary>Returns scoped draft changes and whether the operator requested the JSON editor.</summary>
internal sealed record ConfigurationComplexEditorResult(bool EditJson, IReadOnlyList<PendingChange> Changes);
