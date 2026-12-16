using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Monica.UI.Hosting;

namespace Monica.UI.Shell.Support;

/// <summary>
/// Borrows the Console document’s storage module and the host’s browser lifetime.
/// All keys are auto-prefixed with "mo:" to avoid collisions.
/// </summary>
/// <remarks>Resolve IBrowserStorage from AddUIConsole. The owning document supplies the module resolver.</remarks>
public class BrowserStorage(IJSRuntime jsRuntime, ILogger<BrowserStorage> logger, UIBrowserLifetime lifetime) : IBrowserStorage
{
    private const string QUOTA_EXCEEDED_ERROR = "quota-exceeded";
    private const string STORAGE_UNAVAILABLE_ERROR = "storage-unavailable";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly JsModuleSession _module = new(jsRuntime, "storage", lifetime, "MoConsole.module");

    public async Task<T> GetAsync<T>(string key, T defaultValue, BrowserStorageType storageType = BrowserStorageType.Local)
    {
        try
        {
            var json = await _module.InvokeAsync<string?>(
                "getItem",
                GetStorageTypeName(storageType),
                BrowserStorageKeys.GetPrefixedKey(key));

            if (string.IsNullOrEmpty(json))
                return defaultValue;

            return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? defaultValue;
        }
        catch (JSDisconnectedException)
        {
            return defaultValue;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to get browser storage key '{Key}'", key);
            return defaultValue;
        }
    }

    public async Task SetAsync<T>(string key, T value, BrowserStorageType storageType = BrowserStorageType.Local)
    {
        _ = await TrySetAsync(key, value, storageType);
    }

    public async Task<BrowserStorageWriteResult> TrySetAsync<T>(
        string key,
        T value,
        BrowserStorageType storageType = BrowserStorageType.Local)
    {
        string json;

        try
        {
            json = JsonSerializer.Serialize(value, JsonOptions);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to serialize browser storage key '{Key}'", key);
            return new BrowserStorageWriteResult(BrowserStorageWriteFailureKind.SerializationFailed);
        }

        try
        {
            var failureCode = await _module.InvokeAsync<string?>(
                "trySetItem",
                GetStorageTypeName(storageType),
                BrowserStorageKeys.GetPrefixedKey(key),
                json);

            var result = new BrowserStorageWriteResult(MapWriteFailure(failureCode));
            if (!result.Succeeded)
            {
                logger.LogDebug(
                    "Failed to set browser storage key '{Key}': {FailureKind}",
                    key,
                    result.FailureKind);
            }

            return result;
        }
        catch (JSDisconnectedException)
        {
            return new BrowserStorageWriteResult(BrowserStorageWriteFailureKind.StorageUnavailable);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to set browser storage key '{Key}'", key);
            return new BrowserStorageWriteResult(BrowserStorageWriteFailureKind.Unknown);
        }
    }

    public async Task RemoveAsync(string key, BrowserStorageType storageType = BrowserStorageType.Local)
    {
        try
        {
            await _module.InvokeVoidAsync(
                "removeItem",
                GetStorageTypeName(storageType),
                BrowserStorageKeys.GetPrefixedKey(key));
        }
        catch (JSDisconnectedException)
        {
            // Circuit disconnected, silently ignore
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to remove browser storage key '{Key}'", key);
        }
    }

    public async Task<IReadOnlyList<string>> GetKeysAsync(string category, BrowserStorageType storageType = BrowserStorageType.Local)
    {
        try
        {
            var prefix = BrowserStorageKeys.GetPrefixedKey($"{category}:");
            var keys = await _module.InvokeAsync<string[]>(
                "getKeys",
                GetStorageTypeName(storageType),
                prefix);
            return keys;
        }
        catch (JSDisconnectedException)
        {
            return [];
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to get browser storage keys for category '{Category}'", category);
            return [];
        }
    }

    public async Task<int> ClearCategoryAsync(string category, BrowserStorageType storageType = BrowserStorageType.Local)
    {
        try
        {
            var prefix = BrowserStorageKeys.GetPrefixedKey($"{category}:");
            return await _module.InvokeAsync<int>(
                "clearByPrefix",
                GetStorageTypeName(storageType),
                prefix);
        }
        catch (JSDisconnectedException)
        {
            return 0;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to clear browser storage category '{Category}'", category);
            return 0;
        }
    }

    private static string GetStorageTypeName(BrowserStorageType storageType) =>
        storageType == BrowserStorageType.Session ? "session" : "local";

    private static BrowserStorageWriteFailureKind MapWriteFailure(string? failureCode) => failureCode switch
    {
        null => BrowserStorageWriteFailureKind.None,
        QUOTA_EXCEEDED_ERROR => BrowserStorageWriteFailureKind.QuotaExceeded,
        STORAGE_UNAVAILABLE_ERROR => BrowserStorageWriteFailureKind.StorageUnavailable,
        _ => BrowserStorageWriteFailureKind.Unknown
    };

    public async ValueTask DisposeAsync()
    {
        await _module.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
