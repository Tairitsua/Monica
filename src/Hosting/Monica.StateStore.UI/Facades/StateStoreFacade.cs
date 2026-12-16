using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Localization;
using Monica.Core;
using Monica.Core.Extensions;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Models;
using Monica.Core.Modularity.Services;
using Monica.Modules;
using Monica.StateStore.UI.Models;
using Monica.StateStore.UI.Services.Browser;
using Monica.Core.Results;
using Monica.StateStore.Abstractions;
using Monica.StateStore.Models;
using Monica.StateStore.UI.Localization;
using Monica.StateStore.UI.Support;

namespace Monica.StateStore.UI.Facades;

/// <summary>
/// Scoped permission boundary for provider discovery, key inspection and mutations.
/// </summary>
public sealed class StateStoreFacade(
    IPermissionAuthorizer authorizer,
    IServiceProvider serviceProvider,
    MonicaApplication application,
    IOptions<ModuleStateStoreOption> stateStoreOption,
    IEnumerable<IStateStoreBrowserApi> browserApis,
    IStringLocalizer<StateStoreResource> localizer,
    ILogger<StateStoreFacade> logger)
{
    private readonly IReadOnlyList<IStateStoreBrowserApi> _browserApis = browserApis.ToList();

    #region Provider Discovery

    /// <summary>Captures state store registration evidence without probing backend health.</summary>
    public async Task<Result<StateStoreProviderSnapshot>> GetProviderSnapshotAsync()
    {
        var decision = await authorizer.AuthorizeAsync(StateStorePermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<StateStoreProviderSnapshot>();

        try
        {
            var providers = new List<StateStoreProviderInfo>();
            var keyedServiceKeys = application.Modules.GetKeyedServiceKeys(typeof(ModuleStateStore));

            var failed = 0;
            try
            {
                if (serviceProvider.GetService<IStateStore>() is { } defaultProvider)
                    providers.Add(CreateProviderInfo(null, defaultProvider));
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(ex, "Failed to resolve the unkeyed state store provider.");
            }

            foreach (var key in keyedServiceKeys)
            {
                try
                {
                    var keyedProvider = serviceProvider.GetKeyedService<IStateStore>(key);
                    if (keyedProvider is not null) providers.Add(CreateProviderInfo(key, keyedProvider));
                    else failed++;
                }
                catch (Exception ex)
                {
                    failed++;
                    logger.LogWarning(ex, "Failed to resolve keyed state store provider: {Key}", key);
                }
            }

            if (failed > 0 && providers.Count == 0)
                return Result.Failure<StateStoreProviderSnapshot>(localizer["Service:Errors:ProviderList"]);

            var ordered = providers.OrderByDescending(provider => provider.IsDefaultStateStore)
                .ThenBy(provider => provider.ServiceKey ?? string.Empty, StringComparer.OrdinalIgnoreCase).ToArray();
            return Result.Success(new StateStoreProviderSnapshot(ordered, failed, DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to get registered state store providers.");
            return Result.Failure<StateStoreProviderSnapshot>(localizer["Service:Errors:ProviderList"]);
        }
    }

    private Result<IStateStore> GetProvider(string? serviceKey)
    {
        try
        {
            IStateStore? provider = serviceKey == null
                ? serviceProvider.GetService<IStateStore>()
                : serviceProvider.GetKeyedService<IStateStore>(serviceKey);

            if (provider == null)
            {
                return Result.Failure<IStateStore>(localizer["Service:Errors:ProviderNotFound", serviceKey ?? localizer["Service:Labels:DefaultProvider"]]);
            }

            return Result.Success(provider);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to get state store provider: {ServiceKey}", serviceKey);
            return Result.Failure<IStateStore>(localizer["Service:Errors:ProviderLoad"]);
        }
    }

    private StateStoreProviderInfo CreateProviderInfo(string? serviceKey, IStateStore provider)
    {
        var (providerType, capabilities, providerSnapshot) = GetProviderMetadata(provider);
        var browserApi = GetBrowserApi(providerType, provider);
        var browserFeatures = browserApi.GetFeatures(provider);
        var defaultSearchMode = browserApi.GetDefaultSearchMode(provider);

        var isDefaultStateStore = false;
        if (serviceKey == null)
        {
            var useDistributed = stateStoreOption.Value.UseDistributedProviderAsDefault;
            var isDistributed = provider is IDistributedStateStore;
            isDefaultStateStore = useDistributed == isDistributed;
        }

        return new StateStoreProviderInfo
        {
            ServiceKey = serviceKey,
            ProviderType = providerType,
            Capabilities = capabilities,
            BrowserFeatures = browserFeatures,
            DefaultSearchMode = defaultSearchMode,
            IsDistributed = provider is IDistributedStateStore,
            IsDefaultStateStore = isDefaultStateStore,
            ImplementationType = provider.GetType().Name,
            Target = (provider as IStateStoreTargetMetadata)?.GetTarget(),
            ProfileResolution = providerSnapshot is null ? null : serviceKey is null
                ? ModuleOptionProfileResolution.Default
                : providerSnapshot.HasOptionProfile(serviceKey)
                    ? ModuleOptionProfileResolution.Named
                    : ModuleOptionProfileResolution.DefaultFallback,
            OptionDiagnosticsTarget = providerSnapshot is null
                ? null
                : new ModuleOptionDiagnosticsTarget(
                    providerSnapshot.ModuleKey,
                    serviceKey is null
                        ? ModuleOptionProfileSelector.Default
                        : ModuleOptionProfileSelector.NamedOrDefault(serviceKey))
        };
    }

    private (
        EStateStoreProviderType ProviderType,
        EStateStoreCapabilities Capabilities,
        ModuleRuntimeSnapshot? ProviderSnapshot) GetProviderMetadata(IStateStore provider)
    {
        var providerTypeName = provider.GetType().FullName ?? string.Empty;

        foreach (var snapshot in application.Modules.GetModuleProviders(typeof(ModuleStateStore)))
        {
            if (snapshot.ModuleInstance is not IStateStoreModuleProvider moduleProvider)
            {
                continue;
            }

            if (providerTypeName.Contains(moduleProvider.DisplayName, StringComparison.OrdinalIgnoreCase))
            {
                return (
                    moduleProvider.ProviderType,
                    moduleProvider.Capabilities,
                    snapshot);
            }
        }

        if (provider is IMemoryStateStore)
        {
            return (EStateStoreProviderType.Memory,
                EStateStoreCapabilities.KeyScanning | EStateStoreCapabilities.BulkOperations,
                null);
        }

        return (EStateStoreProviderType.Unknown, EStateStoreCapabilities.BulkOperations, null);
    }

    private IStateStoreBrowserApi GetBrowserApi(EStateStoreProviderType providerType, IStateStore provider)
    {
        return _browserApis.First(api => api.CanHandle(providerType, provider));
    }

    #endregion

    #region Key Operations

    /// <summary>Searches keys within the selected provider.</summary>
    public async Task<Result<StateStoreKeyBrowseResult>> SearchKeysAsync(
        string? serviceKey,
        StateStoreKeyBrowseRequest request,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(StateStorePermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<StateStoreKeyBrowseResult>();

        var providerResult = GetProvider(serviceKey);
        if (providerResult.IsFailure())
        {
            return Result.FromFailure<StateStoreKeyBrowseResult>(providerResult);
        }

        var provider = providerResult.Data
            ?? throw new InvalidOperationException("The state store provider was missing from a successful result.");
        try
        {
            var (providerType, _, _) = GetProviderMetadata(provider);
            var browserApi = GetBrowserApi(providerType, provider);
            var result = await browserApi.BrowseAsync(provider, request, cancellationToken);
            foreach (var item in result.Items)
            {
                LocalizeReadFailure(item);
            }

            return Result.Success(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to search keys for query: {Query}", request.Query);
            return Result.Failure<StateStoreKeyBrowseResult>(localizer["Service:Errors:KeySearch"]);
        }
    }

    /// <summary>Reads one key and its value when available.</summary>
    public async Task<Result<StateStoreKeyInfo>> GetKeyAsync(
        string? serviceKey,
        string key,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(StateStorePermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<StateStoreKeyInfo>();

        var providerResult = GetProvider(serviceKey);
        if (providerResult.IsFailure())
        {
            return Result.FromFailure<StateStoreKeyInfo>(providerResult);
        }

        var provider = providerResult.Data
            ?? throw new InvalidOperationException("The state store provider was missing from a successful result.");
        try
        {
            var (providerType, _, _) = GetProviderMetadata(provider);
            var browserApi = GetBrowserApi(providerType, provider);
            var item = await browserApi.LoadKeyAsync(provider, key, cancellationToken);
            LocalizeReadFailure(item);
            return Result.Success(item);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (KeyNotFoundException)
        {
            return Result.Failure<StateStoreKeyInfo>(localizer["Service:Errors:KeyNotFound", key]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load state store key: {Key}", key);
            return Result.Failure<StateStoreKeyInfo>(localizer["Service:Errors:KeyLoad"]);
        }
    }

    /// <summary>Checks whether the selected key exists.</summary>
    public async Task<Result<bool>> KeyExistsAsync(
        string? serviceKey,
        string key,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(StateStorePermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<bool>();

        var providerResult = GetProvider(serviceKey);
        if (providerResult.IsFailure())
        {
            return Result.FromFailure<bool>(providerResult);
        }

        var provider = providerResult.Data
            ?? throw new InvalidOperationException("The state store provider was missing from a successful result.");
        try
        {
            return Result.Success(await provider.ExistAsync(key, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to check whether key exists: {Key}", key);
            return Result.Failure<bool>(localizer["Service:Errors:KeyCheck"]);
        }
    }

    /// <summary>Writes a key using the supplied concurrency token when present.</summary>
    public async Task<Result> SaveKeyAsync(
        string? serviceKey,
        StateStoreKeyUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(StateStorePermissions.Write, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();

        var providerResult = GetProvider(serviceKey);
        if (providerResult.IsFailure())
        {
            return Result.FromFailure(providerResult);
        }

        var provider = providerResult.Data
            ?? throw new InvalidOperationException("The state store provider was missing from a successful result.");
        if (!CanMutate(provider, EStateStoreBrowserFeatures.Update))
            return Result.Failure(localizer["Evidence:WriteBlocked"]);
        try
        {
            var value = ParseRequestValue(request);

            if (!string.IsNullOrEmpty(request.ETag))
            {
                var (success, _) = await provider.TrySaveStateWithETagAsync(
                    request.Key,
                    value,
                    request.ETag,
                    cancellationToken,
                    request.TTL);

                if (!success)
                {
                    return Result.Failure(provider is IMemoryStateStore
                        ? localizer["Service:Errors:MemoryUpdateRejected"]
                        : localizer["Service:Errors:ETagMismatch"]);
                }
            }
            else
            {
                await provider.SaveStateAsync(request.Key, value, cancellationToken, request.TTL);
            }

            return Result.Success().WithMessage(localizer["Service:Success:KeySaved"]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to save state store key: {Key}", request.Key);
            return Result.Failure(localizer["Service:Errors:KeySave"]);
        }
    }

    /// <summary>Creates a missing key and attempts an authorized readback.</summary>
    public async Task<Result<StateStoreKeyInfo>> CreateKeyAsync(
        string? serviceKey,
        StateStoreKeyUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(StateStorePermissions.Write, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<StateStoreKeyInfo>();

        var providerResult = GetProvider(serviceKey);
        if (providerResult.IsFailure())
        {
            return Result.FromFailure<StateStoreKeyInfo>(providerResult);
        }

        var provider = providerResult.Data
            ?? throw new InvalidOperationException("The state store provider was missing from a successful result.");
        if (!CanMutate(provider, EStateStoreBrowserFeatures.Create))
            return Result.Failure<StateStoreKeyInfo>(localizer["Evidence:WriteBlocked"]);
        try
        {
            var value = ParseRequestValue(request);
            var created = await provider.TrySaveStateIfNotExistsAsync(
                request.Key,
                value,
                cancellationToken,
                request.TTL);

            if (!created)
            {
                return Result.Failure<StateStoreKeyInfo>(localizer["Service:Errors:KeyExists"]);
            }

            var createdKey = await GetKeyAsync(serviceKey, request.Key, cancellationToken);
            var loadedKey = createdKey.Data;
            if (createdKey.IsSuccess() && loadedKey is { Error: null })
            {
                return Result.Success(loadedKey);
            }

            return Result.Success(new StateStoreKeyInfo
            {
                Key = request.Key,
                RawValue = request.Value,
                IsValueLoaded = true,
                IsUnverifiedWrite = true,
                Error = loadedKey?.Error ?? createdKey.Message ?? localizer["Service:Errors:KeyLoad"]
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to create state store key: {Key}", request.Key);
            return Result.Failure<StateStoreKeyInfo>(localizer["Service:Errors:KeyCreate"]);
        }
    }

    /// <summary>Deletes a single key.</summary>
    public async Task<Result> DeleteKeyAsync(
        string? serviceKey,
        string key,
        string? etag = null,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(StateStorePermissions.Delete, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();

        var providerResult = GetProvider(serviceKey);
        if (providerResult.IsFailure())
        {
            return Result.FromFailure(providerResult);
        }

        var provider = providerResult.Data
            ?? throw new InvalidOperationException("The state store provider was missing from a successful result.");
        if (!CanMutate(provider, EStateStoreBrowserFeatures.Delete))
            return Result.Failure(localizer["Evidence:WriteBlocked"]);
        try
        {
            if (etag is null && provider is IStateStoreDiagnosticKeyReader diagnostics)
            {
                var read = await diagnostics.ReadDiagnosticKeyAsync(key, cancellationToken);
                if (read.Outcome == StateStoreDiagnosticKeyOutcome.Incompatible)
                    return Result.Failure(localizer["Evidence:ForeignDelete"]);
                if (read.Outcome == StateStoreDiagnosticKeyOutcome.Missing)
                    return Result.Success().WithMessage(localizer["Service:Success:KeyDeleted"]);
                if (string.IsNullOrEmpty(read.ETag)) return Result.Failure(localizer["Evidence:DeleteWithoutToken"]);
                etag = read.ETag;
            }

            if (!string.IsNullOrEmpty(etag))
            {
                var success = await provider.TryDeleteStateWithETagAsync(key, etag, cancellationToken);
                if (!success)
                {
                    return Result.Failure(localizer["Service:Errors:ETagMismatch"]);
                }
            }
            else
            {
                await provider.DeleteStateAsync(key, cancellationToken);
            }

            return Result.Success().WithMessage(localizer["Service:Success:KeyDeleted"]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to delete state store key: {Key}", key);
            return Result.Failure(localizer["Service:Errors:KeyDelete"]);
        }
    }

    /// <summary>Deletes the specified keys as a batch.</summary>
    public async Task<Result> DeleteKeysAsync(
        string? serviceKey,
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(StateStorePermissions.Delete, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();

        var providerResult = GetProvider(serviceKey);
        if (providerResult.IsFailure())
        {
            return Result.FromFailure(providerResult);
        }

        var provider = providerResult.Data
            ?? throw new InvalidOperationException("The state store provider was missing from a successful result.");
        if (!CanMutate(provider, EStateStoreBrowserFeatures.BulkDelete))
            return Result.Failure(localizer["Evidence:WriteBlocked"]);
        try
        {
            if (provider is IStateStoreDiagnosticKeyReader diagnostics)
            {
                var reads = await Task.WhenAll(keys.Select(key => diagnostics.ReadDiagnosticKeyAsync(key, cancellationToken)));
                if (reads.Any(read => read.Outcome == StateStoreDiagnosticKeyOutcome.Incompatible))
                    return Result.Failure(localizer["Evidence:ForeignDelete"]);

                if (reads.Any(read => read.Outcome == StateStoreDiagnosticKeyOutcome.Found && string.IsNullOrEmpty(read.ETag)))
                    return Result.Failure(localizer["Evidence:DeleteWithoutToken"]);

                var outcomes = await Task.WhenAll(keys.Zip(reads)
                    .Where(pair => pair.Second.Outcome == StateStoreDiagnosticKeyOutcome.Found)
                    .Select(pair => provider.TryDeleteStateWithETagAsync(pair.First, pair.Second.ETag!, cancellationToken)));
                if (outcomes.Any(success => !success))
                    return Result.Failure(localizer["Evidence:BulkConflict"]);
            }
            else
            {
                await provider.DeleteBulkStateAsync(keys, cancellationToken);
            }
            return Result.Success().WithMessage(localizer["Service:Success:KeysDeleted", keys.Count]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to delete state store keys in bulk.");
            return Result.Failure(localizer["Service:Errors:KeysDelete"]);
        }
    }

    #endregion

    private bool CanMutate(IStateStore provider, EStateStoreBrowserFeatures feature)
    {
        var (type, _, _) = GetProviderMetadata(provider);
        return GetBrowserApi(type, provider).GetFeatures(provider).HasFlag(feature);
    }

    private void LocalizeReadFailure(StateStoreKeyInfo item)
    {
        item.Error = item.ReadFailure switch
        {
            StateStoreDiagnosticKeyOutcome.Incompatible => localizer["Evidence:IncompatibleKey"],
            StateStoreDiagnosticKeyOutcome.Missing => localizer["Evidence:MissingKey"],
            _ => item.Error
        };
    }

    private static object? ParseRequestValue(StateStoreKeyUpdateRequest request)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<object>(request.Value);
        }
        catch (System.Text.Json.JsonException)
        {
            return request.Value;
        }
    }
}
