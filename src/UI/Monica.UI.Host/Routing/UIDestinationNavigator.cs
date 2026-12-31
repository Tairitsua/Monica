using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Options;
using Monica.Core.Localization.Abstractions;
using Monica.Modules;
using Monica.UI.Authorization;
using Monica.UI.Hosting;

namespace Monica.UI.Routing;

/// <summary>Coordinates navigation inside one interactive document. Invoke from the circuit dispatcher.</summary>
public sealed class UIDestinationNavigator(
    NavigationManager navigation, IPageCatalog catalog, IPageAccess access,
    ILocalizationCatalog localization, IOptions<ModuleUIHostOption> options) : IDisposable
{
    private sealed record Request(UIDestination Target, string Uri, string? SelectionKey)
    {
        internal TaskCompletionSource<NavigationOutcome> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private Request? _pending;
    private Type? _page;
    private UISurface _surface;
    private UIPageContext? _pageContext;
    private readonly Dictionary<object, (UIPageContext Context, NavigationOutcome? Outcome, Func<JsonElement, bool>? TrySelect)> _contexts = new(ReferenceEqualityComparer.Instance);
    private PageAccessStatus? _status;
    private bool _listening;
    private string? _uri;

    /// <summary>Latest selection, or the page itself when no component contributes context.</summary>
    public UIPageContext? Current => _contexts.Values.LastOrDefault(value => value.Outcome.HasValue).Context
        ?? _contexts.Values.LastOrDefault().Context ?? _pageContext;
    /// <summary>Surface of the current interactive document.</summary>
    public UISurface Surface => _surface;
    /// <summary>Signals a change to the current page or selection.</summary>
    public event Action? Changed;

    /// <summary>Gets visible navigation entries plus explicitly registered, authorized views.</summary>
    public async Task<IReadOnlyList<UIDestination>> ListAsync(CancellationToken ct = default)
    {
        var entries = new List<UIDestination>();
        var navigationItems = await access.GetAuthorizedNavigationAsync(ct);
        foreach (var target in options.Value.Destinations.Values)
        {
            if (catalog.IsComponentEnabled(target.Page) && (await access.EvaluatePageAsync(target.Page, ct)).Status == PageAccessStatus.Allowed)
                entries.Add(Localize(target));
        }
        foreach (var item in navigationItems)
        {
            if (entries.Any(entry => entry.Page == item.Page.ComponentType)) continue;
            var id = "page." + item.Route;
            entries.Add(new UIDestination(id, item.Page.ComponentType, item.ResolveText(localization),
                item.ResolveDescription(localization), null, _ => item.Route));
        }
        return entries;
    }

    private UIDestination Localize(UIDestination target) =>
        catalog.TryGetRegisteredPage(target.Page, out var page)
            ? target.WithTitle(page.ResolveDisplayName(localization)) : target;

    /// <summary>Resolves an enabled destination anew for this caller. Unavailable and denied names return null.</summary>
    public async Task<UIDestination?> FindAsync(string id, CancellationToken ct = default)
    {
        if (options.Value.Destinations.TryGetValue(id, out var target))
            return catalog.IsComponentEnabled(target.Page) &&
                (await access.EvaluatePageAsync(target.Page, ct)).Status == PageAccessStatus.Allowed ? Localize(target) : null;
        return (await ListAsync(ct)).FirstOrDefault(d => d.Id == id);
    }

    /// <summary>Whether opening this target leaves the current document and its circuit.</summary>
    public bool CrossesDocument(UIDestination target) => catalog.GetSurface(target.Page) is { } surface && surface != _surface;

    /// <summary>Opens a local target using normal router guards. A document transition cannot confirm arrival.</summary>
    public async Task<NavigationOutcome> OpenAsync(string id, JsonElement parameters, CancellationToken ct = default)
    {
        var target = await FindAsync(id, ct);
        if (target is null) return NavigationOutcome.Denied;
        var path = target.Build(parameters);
        var uri = navigation.ToAbsoluteUri(path).AbsoluteUri;
        if (!uri.StartsWith(navigation.BaseUri, StringComparison.Ordinal)) throw new InvalidOperationException("Invalid local destination.");
        ct.ThrowIfCancellationRequested();
        _pending?.Completion.TrySetResult(NavigationOutcome.Cancelled);
        var key = target.SelectionKey(parameters);
        var cross = CrossesDocument(target);
        var samePage = !cross && _page == target.Page && _uri == navigation.Uri && _status == PageAccessStatus.Allowed;
        var request = _pending = new Request(target, samePage ? navigation.Uri : uri, key);
        try
        {
            if (samePage && key is not null)
            {
                var select = _contexts.Values.LastOrDefault(view => view.Context.Destination == id && view.TrySelect is not null).TrySelect;
                if (select?.Invoke(parameters) == true)
                    return await request.Completion.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            }
            if (samePage && uri == navigation.Uri)
            {
                if (key is null) return NavigationOutcome.Navigated;
                var shown = _contexts.Values.LastOrDefault(view => view.Outcome is not null &&
                    view.Context.Destination == id && target.SelectionKey(view.Context.Parameters) == key);
                if (shown.Outcome is { } confirmed) return confirmed;
            }
            request = _pending = new Request(target, uri, key);
            navigation.NavigateTo(path, replace: uri == navigation.Uri);
            if (cross) return NavigationOutcome.CrossDocument;
            return await request.Completion.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
        }
        catch (TimeoutException) { return NavigationOutcome.Unconfirmed; }
        finally { if (_pending == request) _pending = null; }
    }

    internal void Cancel(string uri)
    {
        if (_pending is { } request && request.Uri == navigation.ToAbsoluteUri(uri).AbsoluteUri)
            request.Completion.TrySetResult(NavigationOutcome.Cancelled);
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        if (_pending is { } request && request.Uri != args.Location)
            request.Completion.TrySetResult(NavigationOutcome.Cancelled);
        if (_uri == args.Location) return;
        _contexts.Clear();
        _pageContext = null;
        _uri = null;
        Changed?.Invoke();
    }

    internal void PageReady(Type page, PageAccessStatus status, UISurface surface)
    {
        if (!_listening) { navigation.LocationChanged += OnLocationChanged; _listening = true; }
        _surface = surface;
        var current = navigation.Uri;
        if (_pending is { } request && request.Uri == current)
        {
            if (status != PageAccessStatus.Allowed) request.Completion.TrySetResult(
                status == PageAccessStatus.NotFound ? NavigationOutcome.TargetMissing : NavigationOutcome.Denied);
            else if (page == request.Target.Page && request.SelectionKey is null)
                request.Completion.TrySetResult(NavigationOutcome.Navigated);
        }
        if (_page == page && _uri == current && _status == status) return;
        if (status != PageAccessStatus.Allowed) _contexts.Clear();
        _status = status;
        _page = page;
        _uri = current;
        _pageContext = status == PageAccessStatus.Allowed && catalog.TryGetRegisteredPage(page, out var registered)
            ? new("page." + registered.PrimaryRoute, registered.ResolveDisplayName(localization), JsonSerializer.SerializeToElement(new { }))
            : null;
        Changed?.Invoke();
    }

    internal void Publish(object owner, UIPageContext context, NavigationOutcome? outcome, Func<JsonElement, bool>? trySelect = null)
    {
        if (outcome is { } result && _pending is { SelectionKey: not null } request &&
            request.Uri == navigation.Uri && context.Destination == request.Target.Id &&
            request.Target.SelectionKey(context.Parameters) == request.SelectionKey)
            request.Completion.TrySetResult(result);
        if (_contexts.TryGetValue(owner, out var previous) && previous.Outcome == outcome && previous.TrySelect == trySelect &&
            previous.Context.Destination == context.Destination && previous.Context.Title == context.Title &&
            JsonElement.DeepEquals(previous.Context.Parameters, context.Parameters)) return;
        _contexts[owner] = (context, outcome, trySelect);
        Changed?.Invoke();
    }

    internal void Clear(object owner)
    {
        if (_contexts.Remove(owner)) Changed?.Invoke();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_listening) navigation.LocationChanged -= OnLocationChanged;
        _pending?.Completion.TrySetResult(NavigationOutcome.Cancelled);
    }
}
