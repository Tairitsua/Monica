# Browser Storage Guide (`IBrowserStorage`)

## Overview

`AddUIConsole()` registers `IBrowserStorage` per circuit. The service serializes values as JSON in `localStorage` or `sessionStorage`.

## Key Naming Convention

All keys are auto-prefixed with `mo:` by the service. Use the format `{category}:{id}`:

| You pass | Stored as | Example |
|----------|-----------|---------|
| `table:job-instances` | `mo:table:job-instances` | Table sort/page state |
| `theme:data` | `mo:theme:data` | Theme preferences |
| `settings:sidebar` | `mo:settings:sidebar` | Custom UI settings |

**Never include the `mo:` prefix yourself** — the service adds it automatically.

## Core API

```csharp
public interface IBrowserStorage : IAsyncDisposable
{
    // Get a value (returns defaultValue if key missing or on error)
    Task<T> GetAsync<T>(string key, T defaultValue,
        BrowserStorageType storageType = BrowserStorageType.Local);

    // Best-effort write; completion does not report whether persistence succeeded
    Task SetAsync<T>(string key, T value,
        BrowserStorageType storageType = BrowserStorageType.Local);

    // Write a value and inspect Succeeded / FailureKind
    Task<BrowserStorageWriteResult> TrySetAsync<T>(string key, T value,
        BrowserStorageType storageType = BrowserStorageType.Local);

    // Remove a single key
    Task RemoveAsync(string key,
        BrowserStorageType storageType = BrowserStorageType.Local);

    // Get all keys matching a category prefix (e.g. "table" → "mo:table:*")
    Task<IReadOnlyList<string>> GetKeysAsync(string category,
        BrowserStorageType storageType = BrowserStorageType.Local);

    // Clear all keys in a category, returns count removed
    Task<int> ClearCategoryAsync(string category,
        BrowserStorageType storageType = BrowserStorageType.Local);
}
```

**Storage types**: `BrowserStorageType.Local` (default, persists across sessions) or `BrowserStorageType.Session` (cleared when tab closes).

`SetAsync` preserves best-effort behavior and discards write failures. Use `TrySetAsync` when the interface must report whether a preference was saved; inspect `Succeeded` before claiming persistence. Serialization, unavailable-storage, quota, and unclassified failures are returned through `FailureKind`.

## Table State Persistence Pattern

Use one stable ID per table. Restore the selected sort field, direction and page size after the first interactive render, before requesting the initial page. Validate the sort key and page size against the table's supported choices. Save the user's selection when it changes. A data refresh alone needs no storage write.

```csharp
var saved = await storage.GetTableStateAsync("job-instances", defaultPageSize: 20);
await storage.SaveTableStateAsync("job-instances",
    new TablePersistenceState(sortBy, descending, pageSize));
```

`ClearAllTableStatesAsync()` clears the entire table category. A single table can remove its own `table:{id}` key.

## Theme Persistence Pattern

`ThemeStartup` reads `ThemePreference.BrowserStorageKey` (`mo:theme:data`) once before Console CSS paint. The interactive `ThemeProviderHost` restores and writes the same preference through `IBrowserStorage` using the unprefixed `ThemePreference.StorageKey`. Use one owner per document. No other page or layout should subscribe to persist the same preference.

Both camelCase fields are required. `themeKind` is a stable numeric identity. `isDarkMode` is true for dark, false for light, and null to follow the system. For example, Grove following the system is stored as follows.

```json
{"themeKind":11,"isDarkMode":null}
```

The resolved document token may be `grove-dark` or `grove-light`. A media change leaves the preference intact. Unreadable storage or malformed JSON uses the host defaults. Unknown numeric identities resolve to Default while retaining the selected mode. Layout and collapse belong to `ShellState` under `mo:shell:preferences`.

For custom persistence driven by synchronous events, serialize admitted writes, unsubscribe during retirement and drain owned tasks. The injected `ThemeState` and `IBrowserStorage` remain borrowed. See [async lifecycle ownership](blazor-best-practices.md#22-bound-async-work-to-the-component-lifetime).

## Adding Custom State Persistence

To persist a new category of UI state:

### 1. Define a model

```csharp
public record SidebarPersistenceState(bool IsCollapsed, int Width);
```

### 2. Add extension methods

```csharp
public static class BrowserStorageExtensions
{
    private const string SidebarCategory = "sidebar";

    public static Task<SidebarPersistenceState> GetSidebarStateAsync(
        this IBrowserStorage storage, string sidebarId)
    {
        return storage.GetAsync(
            $"{SidebarCategory}:{sidebarId}",
            new SidebarPersistenceState(false, 280));
    }

    public static Task SaveSidebarStateAsync(
        this IBrowserStorage storage, string sidebarId, SidebarPersistenceState state)
    {
        return storage.SetAsync($"{SidebarCategory}:{sidebarId}", state);
    }
}
```

### 3. Use in component

Load state in `OnAfterRenderAsync` after the first interactive render. Wrap dependent UI in `@if (_stateLoaded)` to avoid flashing default values.

## Critical Rules

Use `TrySetAsync` when reporting persistence success. In DevTools or Playwright, inspect the stored key with its `mo:` prefix.
