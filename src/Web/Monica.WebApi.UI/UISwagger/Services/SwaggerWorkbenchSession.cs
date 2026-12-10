using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.WebApi.UI.UISwagger.Models;

namespace Monica.WebApi.UI.UISwagger.Services;

/// <summary>Selection of the workbench's main contract view.</summary>
public enum SwaggerWorkbenchView { AllDocs, DocumentOverview, Operation, Schema }
/// <summary>Scope of the document rail search.</summary>
public enum SwaggerSearchScope { Current, All }

/// <summary>Owns circuit-local navigation, drafts, credentials and latest response snapshots.</summary>
public sealed class SwaggerWorkbenchSession(IOptions<ModuleSwaggerUIOption> options)
{
    public SwaggerWorkbenchView View { get; set; }
    public string? ActiveDocument { get; set; }
    public string? SelectedKey { get; set; }
    public bool RailCollapsed { get; set; }
    public string SearchText { get; set; } = "";
    public SwaggerSearchScope SearchScope { get; set; }
    public HashSet<string> Methods { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool OnlySecured { get; set; }
    public bool HideDeprecated { get; set; }
    public bool ShowPathInTree { get; set; } = options.Value.DefaultShowPathInTree;
    public bool SplitMode { get; set; } = true;
    public HashSet<(string Document, string Tag)> CollapsedTags { get; } = [];
    private readonly Dictionary<string, int> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string, string), SwaggerRequestDraft> _drafts = [];
    private readonly Dictionary<(string, string), SwaggerExecutionSnapshot> _responses = [];
    private readonly Dictionary<(string, string), SwaggerOperationTabs> _tabs = [];
    private readonly Dictionary<string, Dictionary<string, SwaggerAuthCredential>> _authorization = new(StringComparer.OrdinalIgnoreCase);

    public int GetServer(string document) => _servers.GetValueOrDefault(document);
    public void SetServer(string document, int index)
    {
        if (_servers.GetValueOrDefault(document) == index) return;
        _servers[document] = index;
        TouchDocument(document);
    }

    public SwaggerRequestDraft GetDraft(string document, SwaggerOperationModel operation)
    {
        var key = (document, operation.OperationKey);
        if (!_drafts.TryGetValue(key, out var draft))
            _drafts[key] = draft = new SwaggerRequestDraft(operation);
        return draft;
    }

    public SwaggerExecutionSnapshot? GetSnapshot(string document, string operationKey) => _responses.GetValueOrDefault((document, operationKey));

    public void SetSnapshot(string document, string operationKey, SwaggerExecutionSnapshot snapshot) =>
        _responses[(document, operationKey)] = snapshot;

    /// <summary>Releases links to browser-owned blobs belonging to the retiring page, while preserving textual evidence.</summary>
    public void RetireBrowserTokens(IReadOnlySet<string> tokens)
    {
        foreach (var (key, snapshot) in _responses.ToArray())
            if (snapshot.Result.DownloadToken is { } token && tokens.Contains(token))
                _responses[key] = snapshot with { Result = snapshot.Result with { DownloadToken = null, ImageObjectUrl = null } };
    }

    public SwaggerOperationTabs GetTabs(string document, string key)
    {
        if (!_tabs.TryGetValue((document, key), out var tabs)) _tabs[(document, key)] = tabs = new();
        return tabs;
    }

    public Dictionary<string, SwaggerAuthCredential> Credentials(string document)
    {
        if (!_authorization.TryGetValue(document, out var credentials))
            _authorization[document] = credentials = new(StringComparer.Ordinal);
        return credentials;
    }

    public void SetCredential(string document, string scheme, SwaggerAuthCredential? credential)
    {
        if (credential is null || !credential.IsSet) Credentials(document).Remove(scheme);
        else Credentials(document)[scheme] = credential;
        TouchDocument(document);
    }

    /// <summary>Applies or clears one scheme across multiple documents atomically within the circuit session.</summary>
    public void SetCredentialsBatch(IEnumerable<string> documents, string scheme, SwaggerAuthCredential? credential)
    {
        foreach (var document in documents)
            SetCredential(document, scheme, credential);
    }

    /// <summary>Clears all credentials for each specified document.</summary>
    public void ClearCredentials(IEnumerable<string> documents)
    {
        foreach (var document in documents)
        {
            if (_authorization.TryGetValue(document, out var map) && map.Count > 0)
            {
                map.Clear();
                TouchDocument(document);
            }
        }
    }

    public bool HasAuthorization(string document) => Credentials(document).Values.Any(value => value.IsSet);

    public bool HasOperationAuthorization(string document, SwaggerOperationModel operation) =>
        operation.SecurityRequirements.Any(group => group.Length > 0 &&
            group.All(id => Credentials(document).TryGetValue(id, out var credential) && credential.IsSet));

    private void TouchDocument(string document)
    {
        foreach (var (key, draft) in _drafts)
            if (key.Item1.Equals(document, StringComparison.OrdinalIgnoreCase))
                draft.Touch();
    }

    public bool Matches(SwaggerDocumentModel doc, SwaggerOperationModel operation, bool filter = true)
    {
        if (filter && ((Methods.Count > 0 && !Methods.Contains(operation.Method)) ||
            (OnlySecured && !operation.IsSecured) || (HideDeprecated && operation.Deprecated)))
            return false;
        if (string.IsNullOrWhiteSpace(SearchText)) return true;
        var query = SearchText.Trim();
        return new[] { operation.Path, operation.Title, operation.OperationId, operation.Description, operation.Method }
            .Concat(operation.Tags).Any(value => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) ||
            doc.SchemaUsages.Any(pair => pair.Key.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                pair.Value.Any(usage => usage.OperationKey == operation.OperationKey));
    }

    public void ResetFilters()
    {
        SearchText = "";
        Methods.Clear();
        OnlySecured = false;
        HideDeprecated = false;
    }
}

/// <summary>Editable payload, with one monotonic version used to compare captured responses.</summary>
public sealed class SwaggerRequestDraft
{
    public long Version { get; private set; }
    public long InputGeneration { get; private set; }
    public Dictionary<(string Location, string Name), List<string>> Parameters { get; } = [];
    public Dictionary<string, string> FormValues { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> FileNames { get; } = new(StringComparer.Ordinal);
    public string ContentType { get; private set; } = "";
    public string Body { get; private set; } = "";

    public SwaggerRequestDraft(SwaggerOperationModel operation) => Reset(operation);

    public void Touch() => Version++;

    public void ChangeBody(string value)
    {
        if (value == Body) return;
        Body = value;
        Touch();
    }

    public void ChangeMedia(SwaggerMediaType? media)
    {
        ContentType = media?.ContentType ?? "";
        Body = media is null ? "" : SwaggerSampleGenerator.Generate(media.Schema, media.ExampleJson);
        if (ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            Body = ToWireValue(Body);
        FormValues.Clear();
        FileNames.Clear();
        InputGeneration++;
        Touch();
    }

    public void Reset(SwaggerOperationModel operation)
    {
        Parameters.Clear();
        foreach (var parameter in operation.Parameters)
        {
            var json = parameter.ExampleJson ?? parameter.Schema.DefaultJson;
            var values = json is not null && parameter.Schema.Type == "array"
                ? System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonArray : null;
            Parameters[(parameter.Location, parameter.Name)] = values is not null
                ? values.Select(value => ToWireValue(value?.ToJsonString() ?? "null")).ToList()
                : [json is null ? "" : ToWireValue(json)];
        }
        ChangeMedia(PreferredMedia(operation.RequestBody?.Content));
    }

    /// <summary>Prefers application/json or JSON-suffixed media types before falling back to the first declared type.</summary>
    public static SwaggerMediaType? PreferredMedia(IReadOnlyList<SwaggerMediaType>? content)
    {
        if (content is null || content.Count == 0) return null;
        return content.FirstOrDefault(media => media.ContentType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
            ?? content.FirstOrDefault(media => media.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase))
            ?? content[0];
    }

    public static string ToWireValue(string json) => json.StartsWith('"')
        ? System.Text.Json.JsonSerializer.Deserialize<string>(json) ?? "" : json;
}

/// <summary>Per-document credential state, never stored unless explicitly requested by module options.</summary>
public sealed record SwaggerAuthCredential(string Value, string? Username = null)
{
    public bool IsSet => !string.IsNullOrWhiteSpace(Value) || !string.IsNullOrWhiteSpace(Username);
}

/// <summary>Preserves the selected panels for one operation across navigation.</summary>
public sealed class SwaggerOperationTabs
{
    public string? ResponseStatus { get; set; }
    public string? ResponseMedia { get; set; }
    public bool ResponseExample { get; set; }
    public bool RequestExample { get; set; }
    public bool ResponseHeaders { get; set; }
    public bool PreviewExpanded { get; set; } = true;
    public bool PowerShell { get; set; }
    public bool MaskSecrets { get; set; } = true;
}

/// <summary>Latest execution telemetry, bound to the draft version at send time.</summary>
public sealed record SwaggerExecutionSnapshot(long DraftVersion, SwaggerHttpResult Result);

