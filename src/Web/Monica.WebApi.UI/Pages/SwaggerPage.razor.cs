using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Monica.Modules;
using Monica.UI.Routing;
using Monica.UI.Shell.State;
using Monica.UI.Hosting;
using Monica.WebApi.UI.Localization;
using Monica.WebApi.UI.Components;
using Monica.WebApi.UI.Models;
using Monica.WebApi.UI.Services;
using Monica.WebApi.UI.Support;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.WebApi.UI.Pages;

/// <summary>Owns the routed workbench's browser lifetime and coordinates its circuit-local selection.</summary>
public partial class SwaggerPage
{
    private const string MODULE_ASSET = "_content/Monica.WebApi.UI/Swagger/swagger-workbench.js";

    [Inject] private IStringLocalizer<SwaggerUiResource> L { get; set; } = null!;
    [Inject] public SwaggerWorkbenchSession Session { get; set; } = null!;
    [Inject] public SwaggerCrossDocumentIndex Index { get; set; } = null!;
    /// <summary>The optional navigation shell. Without it the workspace owns all toolbar actions.</summary>
    [CascadingParameter] public ShellState? Shell { get; set; }
    [CascadingParameter] private PagePresentation? Presentation { get; set; }
    [Inject] public NavigationManager Navigation { get; set; } = null!;
    [Inject] private MoDialogs Dialogs { get; set; } = null!;
    [Inject] private IOptions<ModuleSwaggerUIOption> Options { get; set; } = null!;
    [Inject] private UIBrowserLifetime Browser { get; set; } = null!;
    [Inject] private IJSRuntime JS { get; set; } = null!;

    [SupplyParameterFromQuery(Name = "document")] public string? DocumentName { get; set; }
    [SupplyParameterFromQuery(Name = "view")] public string? RequestedView { get; set; }
    [SupplyParameterFromQuery(Name = "op")] public string? RequestedOperation { get; set; }
    [SupplyParameterFromQuery(Name = "schema")] public string? RequestedSchema { get; set; }

    private readonly CancellationTokenSource _lifetime = new();
    private IDisposable? _exitOwner;
    private SwaggerHttpInteropSession? _http;
    private DotNetObjectReference<SwaggerPage>? _callback;
    private MoDialogSession? _quickSearchDialog;
    private ElementReference _root;
    private bool _disposed, _authOpen, _authBatchMode, _jsonOpen, _focusSearch, _focusRailToggle;
    private string? _authDocument;
    private SwaggerDocumentModel? _jsonDocument;
    private SwaggerSchemaInspectorSheet? _schemaSheet;
    private Task? _retirement;
    private long _routeVersion;
    private readonly Dictionary<(string, string), string> _running = [];
    private readonly HashSet<string> _browserTokens = [];
    private readonly Dictionary<string, ElementReference> _fileInputs = new(StringComparer.Ordinal);

    public bool DrawerOpen { get; private set; }
    public string? HomeHref { get; private set; }
    public ModuleSwaggerUIOption Configuration => Options.Value;
    public SwaggerDocumentSnapshot? ActiveSnapshot => Index.GetSnapshot(Session.ActiveDocument);
    public SwaggerDocumentModel? ActiveDocument => ActiveSnapshot?.Document;
    public SwaggerOperationModel? SelectedOperation => Session.View == SwaggerWorkbenchView.Operation
        ? ActiveDocument?.Operations.FirstOrDefault(operation => operation.OperationKey == Session.SelectedKey) : null;
    public IReadOnlyDictionary<string, ElementReference> FileInputs => _fileInputs;

    protected override void OnInitialized()
    {
        _exitOwner = Shell?.RegisterFocusModeExitOwner();
        if (!RendererInfo.IsInteractive) return;
        Index.Changed += ExternalChanged;
        if (Shell is not null) Shell.OnChanged += ExternalChanged;
    }

    protected override async Task OnParametersSetAsync()
    {
        var routeVersion = ++_routeVersion;
        var name = Index.DocumentNames.FirstOrDefault(name => name.Equals(DocumentName, StringComparison.OrdinalIgnoreCase))
            ?? Index.DocumentNames.FirstOrDefault();
        var previous = (Session.ActiveDocument, Session.SelectedKey);
        Session.ActiveDocument = name;
        Session.SelectedKey = RequestedOperation ?? RequestedSchema;
        Session.View = Index.DocumentNames.Count > 1 && (RequestedView == "all" || DocumentName is null && Session.SelectedKey is null)
            ? SwaggerWorkbenchView.AllDocs : RequestedOperation is not null
                ? SwaggerWorkbenchView.Operation : RequestedSchema is not null ? SwaggerWorkbenchView.Schema : SwaggerWorkbenchView.DocumentOverview;
        if (previous != (Session.ActiveDocument, Session.SelectedKey))
        {
            _fileInputs.Clear();
            if (SelectedOperation is { } selected && name is not null)
            {
                var draft = Session.GetDraft(name, selected);
                if (draft.FileNames.Count > 0) { draft.FileNames.Clear(); draft.Touch(); }
            }
        }

        try
        {
            var token = _lifetime.Token;
            HomeHref = Presentation?.ResolveHomeAsync is { } resolveHome
                ? SwaggerWorkbenchLinks.Resolve(Navigation.BaseUri, await resolveHome(WorkbenchRoutes.Swagger, token))
                : null;
            if (_disposed || routeVersion != _routeVersion || name is null) return;

            // Prime the selected document during prerender. Let the circuit connect before
            // competing with the rest of the overview for request threads.
            if (!RendererInfo.IsInteractive)
                Index.StartLoading(name);
            else if (Session.View == SwaggerWorkbenchView.AllDocs || Session.SearchScope == SwaggerSearchScope.All)
                Index.StartLoading(null);

            if (Session.View == SwaggerWorkbenchView.AllDocs) return;
            if (RendererInfo.IsInteractive) await Index.LoadDocumentAsync(name, cancellationToken: token);

            if (!_disposed && routeVersion == _routeVersion)
            {
                var invalidSelection = ActiveDocument is { } doc &&
                    (Session.View == SwaggerWorkbenchView.Operation && !doc.Operations.Any(operation => operation.OperationKey == Session.SelectedKey) ||
                     Session.View == SwaggerWorkbenchView.Schema && (Session.SelectedKey is null || !doc.Schemas.ContainsKey(Session.SelectedKey)));
                if (invalidSelection)
                    NavigateSelection(name, SwaggerWorkbenchView.DocumentOverview, null, replace: true);
                else if (DocumentName is not null && DocumentName != name)
                    NavigateSelection(name, Session.View, Session.SelectedKey, replace: true);
            }
        }
        catch (OperationCanceledException) when (_disposed) { }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && !_disposed)
        {
            var asset = Assets[MODULE_ASSET];
            _http = new SwaggerHttpInteropSession(JS, $"./{asset}", Browser.Closed);
            _callback = DotNetObjectReference.Create(this);
            await InitializeInteropAsync();
        }
        if (_disposed || _http is null) return;
        if (_focusSearch)
        {
            _focusSearch = false;
            await _http.InvokeVoidAsync("focusSearch", _root, ".sw-search input");
        }
        if (!_disposed && _focusRailToggle)
        {
            _focusRailToggle = false;
            await _http.InvokeVoidAsync("focusSearch", _root, "#sw-rail-toggle");
        }
    }

    private async Task InitializeInteropAsync()
    {
        try
        {
            await _http!.InvokeVoidAsync("attachWorkspaceHelpers", _callback, _root, ".sw-search input");
            if (Configuration.PersistAuthorization)
            {
                foreach (var name in Index.DocumentNames)
                {
                    if (_disposed) return;
                    var json = await _http.InvokeAsync<string?>("getSessionAuth", StorageKey(name));
                    if (json is null) continue;
                    try
                    {
                        foreach (var (id, value) in JsonSerializer.Deserialize<Dictionary<string, SwaggerAuthCredential>>(json) ?? [])
                            Session.SetCredential(name, id, value);
                    }
                    catch (JsonException) { }
                }
                Changed();
            }
        }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) when (_disposed) { }
        catch (OperationCanceledException) when (_disposed) { }
    }

    public void Changed()
    {
        if (!_disposed) StateHasChanged();
    }

    private void ExternalChanged()
    {
        if (!_disposed) _ = InvokeAsync(() => { if (!_disposed) StateHasChanged(); });
    }

    public void ShowAll() => Select(null, SwaggerWorkbenchView.AllDocs);
    public void ShowDocument(string document) => Select(document, SwaggerWorkbenchView.DocumentOverview);
    public void ShowOperation(string document, string key) => Select(document, SwaggerWorkbenchView.Operation, key);
    public void ShowSchema(string document, string key) => Select(document, SwaggerWorkbenchView.Schema, key);

    private void Select(string? document, SwaggerWorkbenchView view, string? key = null)
    {
        if (DrawerOpen) { DrawerOpen = false; _focusRailToggle = true; }
        NavigateSelection(document, view, key);
        Changed();
    }

    private void NavigateSelection(string? document, SwaggerWorkbenchView view, string? key, bool replace = false)
    {
        var href = WorkbenchRoutes.Swagger.TrimStart('/') + (view == SwaggerWorkbenchView.AllDocs
            ? "?view=all"
            : "?document=" + Uri.EscapeDataString(document!));
        if (view == SwaggerWorkbenchView.Operation) href += "&op=" + Uri.EscapeDataString(key!);
        else if (view == SwaggerWorkbenchView.Schema) href += "&schema=" + Uri.EscapeDataString(key!);
        Navigation.NavigateTo(href, replace: replace);
    }

    public async Task ChangeSearchScopeAsync(SwaggerSearchScope scope)
    {
        Session.SearchScope = scope;
        Changed();
        if (scope == SwaggerSearchScope.All)
            await Index.EnsureAllLoadedAsync(_lifetime.Token);
    }

    public async Task FilterMethodAsync(string method, bool all)
    {
        Session.Methods.Clear();
        Session.Methods.Add(method);
        await ChangeSearchScopeAsync(all ? SwaggerSearchScope.All : SwaggerSearchScope.Current);
    }

    public async Task RefreshAllAsync() => await Index.RefreshAllAsync(_lifetime.Token);
    public async Task RetryAsync(string name) => await Index.LoadDocumentAsync(name, true, _lifetime.Token);
    public void OpenRawJson(SwaggerDocumentModel document) { _jsonDocument = document; _jsonOpen = true; Changed(); }
    public string RawJsonHref(SwaggerDocumentModel document) => Navigation.ToAbsoluteUri($"swagger/{Uri.EscapeDataString(document.Name)}/swagger.json").AbsoluteUri;
    public void OpenAuth(string name) { _authDocument = name; _authBatchMode = false; _authOpen = true; Changed(); }
    public void OpenBatchAuth() { _authDocument = Session.ActiveDocument; _authBatchMode = true; _authOpen = true; Changed(); }
    public void InspectSchema(string document, string name) => _schemaSheet?.Show(document, name);

    private string StorageKey(string name) => $"mo:swagger:auth:{Navigation.BaseUri}:{name}";

    public async Task SaveCredentialAsync(string document, string scheme, SwaggerAuthCredential? credential)
    {
        Session.SetCredential(document, scheme, credential);
        Changed();
        await PersistDocumentCredentialsAsync(document);
    }

    /// <summary>Applies every scheme to the specified documents before writing the session snapshots.</summary>
    public Task SaveCredentialsBatchAsync(IReadOnlyCollection<string> documents, IReadOnlyDictionary<string, SwaggerAuthCredential?> updates)
    {
        foreach (var (scheme, credential) in updates)
            Session.SetCredentialsBatch(documents, scheme, credential);
        return PersistCredentialChangesAsync(documents);
    }

    /// <summary>Clears the specified documents and persists the resulting session snapshots when enabled.</summary>
    public Task ClearCredentialsBatchAsync(IReadOnlyCollection<string> documents)
    {
        Session.ClearCredentials(documents);
        return PersistCredentialChangesAsync(documents);
    }

    internal async Task PersistCredentialChangesAsync(IReadOnlyCollection<string> documents)
    {
        Changed();
        foreach (var document in documents)
            await PersistDocumentCredentialsAsync(document);
    }

    private async Task PersistDocumentCredentialsAsync(string document)
    {
        if (!Configuration.PersistAuthorization || _http is null || _disposed) return;
        var values = Session.Credentials(document);
        if (values.Count == 0)
            await _http.InvokeVoidAsync("removeSessionAuth", StorageKey(document));
        else
            await _http.InvokeVoidAsync("setSessionAuth", StorageKey(document), JsonSerializer.Serialize(values));
    }

    /// <summary>Opens one workbench palette and applies its accepted selection after cleanup.</summary>
    public async Task OpenQuickSearchAsync()
    {
        if (_disposed || _quickSearchDialog is not null) return;
        var reference = Dialogs.Open<SwaggerQuickSearchDialog>(L["Top:QuickSearch"]);
        _quickSearchDialog = reference;
        try
        {
            var result = await reference.Completion;
            await reference.Retirement;
            if (!_disposed && result is { Accepted: true, Value: SwaggerQuickSearchSelection selection })
            {
                if (selection.Kind == SwaggerQuickSearchKind.Api) ShowOperation(selection.Document, selection.Key);
                else if (selection.Kind == SwaggerQuickSearchKind.Schema) ShowSchema(selection.Document, selection.Key);
                else Navigation.NavigateTo(selection.Key);
            }
        }
        finally
        {
            if (ReferenceEquals(_quickSearchDialog, reference))
                _quickSearchDialog = null;
        }
    }

    [JSInvokable]
    public async Task ToggleRailAsync()
    {
        if (_disposed) return;

        var isNarrow = _http is null ? false : await _http.InvokeAsync<bool?>("isNarrow", _root);
        if (_disposed || isNarrow is null) return;

        if (isNarrow.Value)
        {
            if (DrawerOpen)
            {
                await CloseRailAsync();
                return;
            }

            DrawerOpen = true;
            _focusSearch = true;
        }
        else
        {
            Session.RailCollapsed = !Session.RailCollapsed;
        }

        Changed();
    }

    [JSInvokable]
    public Task FocusRailSearchAsync()
    {
        if (_disposed) return Task.CompletedTask;
        Session.RailCollapsed = false;
        DrawerOpen = true;
        _focusSearch = true;
        return InvokeAsync(StateHasChanged);
    }

    [JSInvokable]
    public Task CloseRailAsync()
    {
        if (_disposed) return Task.CompletedTask;
        DrawerOpen = false;
        _focusRailToggle = true;
        return InvokeAsync(StateHasChanged);
    }

    public void RegisterFileInput(string name, ElementReference reference) => _fileInputs[name] = reference;

    public bool IsRunning(string document, string operation) => _running.ContainsKey((document, operation));
    public async Task CancelAsync(string document, string operation)
    {
        if (_http is not null && _running.TryGetValue((document, operation), out var id))
            await _http.InvokeVoidAsync("abortRequest", id);
    }

    [JSInvokable]
    public Task ExecuteShortcutAsync() => !_disposed && ActiveDocument is { } doc && SelectedOperation is { IsDocumentationOnly: false } operation
        ? ExecuteAsync(doc, operation) : Task.CompletedTask;

    public async Task ExecuteAsync(SwaggerDocumentModel document, SwaggerOperationModel operation)
    {
        if (_disposed || _http is null || operation.IsDocumentationOnly || IsRunning(document.Name, operation.OperationKey)) return;
        var draft = Session.GetDraft(document.Name, operation);
        var key = (document.Name, operation.OperationKey);
        var version = draft.Version;
        var requestId = Guid.NewGuid().ToString("N");
        _running[key] = requestId;
        Changed();
        SwaggerHttpResult result;
        try
        {
            var missing = operation.Parameters.FirstOrDefault(parameter => parameter.Required && parameter.Location != "Cookie" &&
                draft.Parameters[(parameter.Location, parameter.Name)].All(string.IsNullOrWhiteSpace));
            if (missing is not null)
                throw new ArgumentException(L["Request:RequiredValue", missing.Name]);
            if (draft.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase))
                using (JsonDocument.Parse(draft.Body)) { }
            var spec = SwaggerCurlBuilder.BuildRequest(document, operation, draft, Session.GetServer(document.Name),
                new Uri(Navigation.BaseUri), Session.Credentials(document.Name), Configuration.MaxInlineResponseBytes);
            result = await _http.ExecuteAsync(requestId, spec, new Dictionary<string, ElementReference>(_fileInputs));
        }
        catch (Exception exception) when (exception is JSException or ArgumentException or JsonException or InvalidOperationException)
        {
            result = new SwaggerHttpResult(Error: exception.Message);
        }
        finally { _running.Remove(key); }
        if (_disposed) return;

        if (Session.GetSnapshot(document.Name, operation.OperationKey)?.Result.DownloadToken is { } token)
        {
            await _http.InvokeVoidAsync("releaseResponse", token);
            _browserTokens.Remove(token);
        }
        if (result.DownloadToken is { } retained)
            _browserTokens.Add(retained);
        Session.SetSnapshot(document.Name, operation.OperationKey, new SwaggerExecutionSnapshot(version, result));
        Changed();
    }

    public async Task DownloadAsync(string token, string? contentType = null)
    {
        var suffix = contentType?.Split(';')[0] switch
        {
            "application/json" => ".json", "text/plain" => ".txt",
            "image/png" => ".png", "image/jpeg" => ".jpg", "application/pdf" => ".pdf",
            "application/zip" => ".zip", _ => ".bin"
        };
        if (_http is not null)
            await _http.InvokeVoidAsync("downloadResponse", token, "response" + suffix);
    }

    public ValueTask DisposeAsync() => new(_retirement ??= RetireAsync());

    private async Task RetireAsync()
    {
        _disposed = true;
        Index.Changed -= ExternalChanged;
        if (Shell is not null) Shell.OnChanged -= ExternalChanged;
        _exitOwner?.Dispose();
        _lifetime.Cancel();
        var dialog = _quickSearchDialog;
        dialog?.Cancel();
        try
        {
            try
            {
                if (dialog is not null) await dialog.Retirement;
            }
            finally
            {
                if (_http is not null) await _http.DisposeAsync();
            }
        }
        finally
        {
            _callback?.Dispose();
            Session.RetireBrowserTokens(_browserTokens);
            _lifetime.Dispose();
        }
    }
}
