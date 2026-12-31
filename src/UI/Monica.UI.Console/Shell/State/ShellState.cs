using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.UI.Authorization;
using Monica.UI.Routing;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;

namespace Monica.UI.Shell.State;

/// <summary>
/// Owns navigation preferences for one Blazor circuit. Browser preferences take precedence over host defaults.
/// </summary>
/// <remarks>
/// The shell calls <see cref="InitializeAsync"/> after its first interactive render. Browser storage is owned by
/// dependency injection; this state does not dispose it. Changes preserve the routed page instance.
/// </remarks>
public sealed class ShellState(IOptions<ModuleShellUIOption> options, IBrowserStorage storage)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ShellNavigationLayout _defaultLayout = Normalize(options.Value.DefaultNavigationLayout);
    private Task? _initialization;
    private readonly Dictionary<string, bool> _focusOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<object> _focusExitOwners = [];
    private string? _activeScope;
    private bool _routeDefault;
    private bool _focusSuppressed;

    /// <summary>Whether the Shell owns the global search shortcut while its navigation is visible.</summary>
    public bool EnableNavBarSearch { get; } = options.Value.EnableNavBarSearch;

    /// <summary>Gets whether Shell chrome is currently hidden. This state is never persisted to browser preferences.</summary>
    public bool IsFocusMode { get; private set; }

    /// <summary>Gets whether a mounted page provides its own focus-mode exit control.</summary>
    public bool ActivePageOwnsFocusExit { get; private set; }

    /// <summary>
    /// Applies the active focus scope's default or its circuit-local manual override. Pages sharing a UI module or
    /// workbench pass the same scope key so focus mode stays consistent across routes in that module.
    /// </summary>
    public void SyncRouteDefault(string focusScope, bool defaultFocusMode)
    {
        _activeScope = focusScope.Trim().Trim('/');
        _routeDefault = defaultFocusMode;
        _focusSuppressed = false;
        ApplyRouteFocus();
    }

    /// <summary>Sets the runtime focus override for the active focus scope without changing persistent layout preferences.</summary>
    public void SetFocusMode(bool enabled)
    {
        if (_focusSuppressed)
            return;
        if (_activeScope is not null)
            _focusOverrides[_activeScope] = enabled;
        ApplyFocus(enabled);
    }

    /// <summary>Toggles Shell chrome without replacing the routed component.</summary>
    public void ToggleFocusMode() => SetFocusMode(!IsFocusMode);

    /// <summary>Claims an exit control until this mount's token is disposed.</summary>
    /// <remarks>Mark the active exit button with <c>data-mo-toggle-focus</c> and <c>aria-keyshortcuts="Alt+Shift+F"</c>.</remarks>
    public IDisposable RegisterFocusModeExitOwner()
    {
        var token = new ExitOwner(this);
        var hadOwner = ActivePageOwnsFocusExit;
        _focusExitOwners.Add(token);
        ActivePageOwnsFocusExit = true;
        if (!hadOwner)
            OnChanged?.Invoke();
        return token;
    }

    internal void SyncRoute(Type page, PageDefinition? registration, PageAccessStatus status)
    {
        SyncRouteDefault(registration?.FocusScope ?? page.FullName ?? page.Name, registration?.DefaultFocusMode ?? false);
        if (status != PageAccessStatus.Allowed)
            SuppressRouteFocus();
    }

    internal void SuppressRouteFocus()
    {
        _focusSuppressed = true;
        ApplyFocus(false);
    }

    private void ApplyRouteFocus() => ApplyFocus(
        !_focusSuppressed && (_activeScope is not null && _focusOverrides.TryGetValue(_activeScope, out var value)
            ? value : _routeDefault));

    private void ApplyFocus(bool enabled)
    {
        if (IsFocusMode == enabled)
            return;
        IsFocusMode = enabled;
        OnChanged?.Invoke();
    }

    private sealed class ExitOwner(ShellState owner) : IDisposable
    {
        public void Dispose()
        {
            if (owner._focusExitOwners.Remove(this) && owner._focusExitOwners.Count == 0)
            {
                owner.ActivePageOwnsFocusExit = false;
                owner.OnChanged?.Invoke();
            }
        }
    }

    /// <summary>Raised when layout or sidebar visibility changes.</summary>
    public event Action? OnChanged;

    /// <summary>Gets the current desktop layout, initially the configured host default.</summary>
    public ShellNavigationLayout Layout { get; private set; } = Normalize(options.Value.DefaultNavigationLayout);

    /// <summary>Gets whether only the category rail remains visible on desktop.</summary>
    public bool SidebarCollapsed { get; private set; }

    private bool _companionRail;
    internal bool ExpandBesideCompanion { get; private set; }
    internal bool EffectiveSidebarCollapsed => _companionRail ? !ExpandBesideCompanion : SidebarCollapsed;

    internal void SetCompanionRail(bool compact)
    {
        if (_companionRail == compact) return;
        _companionRail = compact;
        ExpandBesideCompanion = false;
        OnChanged?.Invoke();
    }

    /// <summary>
    /// Restores local browser preferences once. Call only after interactive rendering makes JS interop available.
    /// </summary>
    public Task InitializeAsync() => _initialization ??= RestoreAsync();

    /// <summary>Applies and persists a desktop layout. Mobile navigation remains a temporary drawer.</summary>
    public Task SetLayoutAsync(ShellNavigationLayout layout) => UpdateAsync(Normalize(layout), toggleCollapsed: false);

    /// <summary>Toggles the desktop sidebar. Temporary companion arrangements never change saved preferences.</summary>
    public Task ToggleSidebarAsync()
    {
        if (!_companionRail) return UpdateAsync(null, toggleCollapsed: true);
        ExpandBesideCompanion = !ExpandBesideCompanion;
        OnChanged?.Invoke();
        return Task.CompletedTask;
    }

    private async Task RestoreAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var saved = await storage.GetAsync<Preferences?>("shell:preferences", null);
            if (saved is null)
            {
                return;
            }

            Layout = Enum.IsDefined(saved.Layout) ? saved.Layout : _defaultLayout;
            SidebarCollapsed = saved.SidebarCollapsed;
            OnChanged?.Invoke();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task UpdateAsync(ShellNavigationLayout? requestedLayout, bool toggleCollapsed)
    {
        await InitializeAsync();
        await _gate.WaitAsync();
        try
        {
            var layout = requestedLayout ?? Layout;
            var collapsed = toggleCollapsed ? !SidebarCollapsed : SidebarCollapsed;
            if (Layout == layout && SidebarCollapsed == collapsed)
            {
                return;
            }

            Layout = layout;
            SidebarCollapsed = collapsed;
            OnChanged?.Invoke();
            await storage.SetAsync("shell:preferences", new Preferences(Layout, SidebarCollapsed));
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ShellNavigationLayout Normalize(ShellNavigationLayout layout) =>
        Enum.IsDefined(layout) ? layout : ShellNavigationLayout.Sidebar;

    private sealed record Preferences(ShellNavigationLayout Layout, bool SidebarCollapsed);
}
