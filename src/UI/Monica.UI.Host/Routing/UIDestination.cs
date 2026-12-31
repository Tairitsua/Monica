using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;

namespace Monica.UI.Routing;

/// <summary>A stable, document-independent name for an enabled page and its optional view parameters.</summary>
public sealed class UIDestination
{
    private static readonly JsonSerializerOptions JSON = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly Func<JsonElement, string> _build;
    private readonly Func<JsonElement, string?>? _selectionKey;

    internal UIDestination(string id, Type page, string title, string? description, Type? parameters,
        Func<JsonElement, string> build, Func<JsonElement, string?>? selectionKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
        Page = page;
        Title = title;
        Description = description;
        Parameters = parameters;
        _build = build;
        _selectionKey = selectionKey;
    }

    /// <summary>Stable name saved with bookmarks and shared views.</summary>
    public string Id { get; }
    /// <summary>Component that owns the destination and its existing access policy.</summary>
    public Type Page { get; }
    /// <summary>Display title, localized for registered navigation entries.</summary>
    public string Title { get; }
    /// <summary>Optional search description.</summary>
    public string? Description { get; }
    /// <summary>Declared parameter contract. Null for a parameterless destination.</summary>
    public Type? Parameters { get; }

    /// <summary>Declares a trusted local route builder. Encode each opaque path segment or query value.
    /// For object-level receipts, return the requested identity from selectionKey and null for an unselected view.</summary>
    public static UIDestination Create<TPage, TParameters>(string id, string title,
        Func<TParameters, string> build, Func<TParameters, string?>? selectionKey = null, string? description = null)
        where TPage : IComponent where TParameters : class =>
        new(id, typeof(TPage), title, description, typeof(TParameters),
            json => build(json.Deserialize<TParameters>(JSON) ?? throw new JsonException()),
            selectionKey is null ? null : json => selectionKey(json.Deserialize<TParameters>(JSON)!));

    /// <summary>Creates a base-relative link using only the named query values.</summary>
    public static string Query(string route, params (string Key, string? Value)[] values) =>
        QueryHelpers.AddQueryString(route.TrimStart('/'), values.Where(pair => pair.Value is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value));

    /// <summary>Resolves an object of declared parameters. Unknown fields and non-local paths are rejected.</summary>
    public string Build(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            Parameters is null && parameters.EnumerateObject().Any())
            throw new ArgumentException($"Invalid parameters for '{Id}'.");
        var local = _build(parameters);
        if (local.StartsWith("//", StringComparison.Ordinal) || local.Contains('\\') ||
            Uri.TryCreate(local.TrimStart('/'), UriKind.Absolute, out _) ||
            local.Split('?', '#')[0].Split('/').Any(part => Uri.UnescapeDataString(part) is ".." or "."))
            throw new InvalidOperationException("Destination must be local to the application.");
        return local.TrimStart('/');
    }

    internal string? SelectionKey(JsonElement parameters) => _selectionKey?.Invoke(parameters);

    internal UIDestination WithTitle(string title) =>
        new(Id, Page, title, Description, Parameters, _build, _selectionKey);
}

/// <summary>Immutable page selection contributed by an active view. Include only context appropriate for consumers.</summary>
public sealed record UIPageContext(string Destination, string Title, JsonElement Parameters)
{
    /// <summary>Captures immutable values using web JSON casing. Do not pass live components or editor drafts.</summary>
    public static UIPageContext For(string destination, string title, object parameters) =>
        new(destination, title, JsonSerializer.SerializeToElement(parameters, JsonSerializerOptions.Web));
}

/// <summary>Navigation outcome. Navigated means the view rendered, Located also confirms its selected data.</summary>
public enum NavigationOutcome
{
    Navigated, Located, TargetMissing, TargetReplaced, Denied, Cancelled, CrossDocument, Unconfirmed
}
