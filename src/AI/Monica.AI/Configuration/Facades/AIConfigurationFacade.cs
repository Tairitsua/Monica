using Monica.Core.Authorization;
using Monica.Core.Configuration;
using Monica.Modules;
using Monica.AI.Abstractions;
using Monica.AI.Configuration.Models;
using Monica.AI.Configuration.Services;
using Monica.AI.Services;
using Monica.AI.Models;
using Monica.AI.Providers;
using Monica.Core.Results;

namespace Monica.AI.Configuration.Facades;

/// <summary>
/// Operator-facing provider/model management. Reads require AI.View and changes and tests require AI.Manage. Keys are write-only, protected by the host key ring, and absent from returned snapshots.
/// </summary>
public sealed class AIConfigurationFacade
{
    private readonly AIConfigurationService _configuration;
    private readonly IOptionsEditor<OptionsAIProviders>? _editor;
    private readonly IAIProviderFactory _providers;
    private readonly AIModelCatalog _catalog;

    private readonly IPermissionAuthorizer authorizer;

    internal AIConfigurationFacade(
        IPermissionAuthorizer authorizer,
        AIConfigurationService configuration, IAIProviderFactory providers, AIModelCatalog catalog,
        IOptionsEditor<OptionsAIProviders>? editor = null)
    {
        this.authorizer = authorizer;
        _configuration = configuration;
        _editor = editor;
        _providers = providers;
        _catalog = catalog;
    }

    /// <summary>Reloads host settings and returns their current revision and credential-free effective values.</summary>
    public async Task<Result<AIConfigurationSnapshot>> GetAsync(CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.View, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<AIConfigurationSnapshot>();
        var canManage = (await authorizer.AuthorizeAsync(AIPermissions.Manage, ct: ct)).IsAllowed;
        return await ExecuteAsync(async () =>
        {
            if (canManage && _editor is not null)
            {
                try { return await _configuration.ReadAsync(_editor, ct); }
                catch (UnauthorizedAccessException) { /* AI.View still permits the public provider catalog. */ }
            }

            var snapshot = _configuration.GetSnapshot();
            if (canManage && _editor is null) return snapshot;

            return snapshot with
            {
                Providers = snapshot.Providers.Select(provider => provider with
                {
                    Configuration = provider.Configuration with
                    {
                        BaseUrl = null, SystemPrompt = null, PromptCacheKey = null, Organization = null, Project = null
                    },
                    ValidationErrors = provider.ValidationErrors.Count == 0 ? [] : ["Provider configuration is invalid."]
                }).ToArray()
            };
        });
    }

    /// <summary>
    /// Creates or replaces a persisted provider override at the supplied revision. A null or empty API key keeps
    /// the existing key; <paramref name="clearApiKey"/> explicitly removes it. New requests see saved changes.
    /// </summary>
    public async Task<Result<AIConfigurationSnapshot>> UpsertProviderAsync(
        AIProviderConfiguration configuration,
        string? apiKey,
        bool clearApiKey,
        OptionsRevision expectedRevision,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<AIConfigurationSnapshot>();
        return await EditAsync(editor => _configuration.UpsertAsync(editor, configuration, apiKey, clearApiKey, expectedRevision, ct));
    }

    /// <summary>Deletes a runtime-created provider. Code-defined providers can be disabled but not deleted.</summary>
    public async Task<Result<AIConfigurationSnapshot>> RemoveProviderAsync(string providerId, OptionsRevision expectedRevision, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<AIConfigurationSnapshot>();
        return await EditAsync(editor => _configuration.RemoveAsync(editor, providerId, expectedRevision, reset: false, ct));
    }

    /// <summary>Removes a persisted override and restores all code-defined values, including the code credential.</summary>
    public async Task<Result<AIConfigurationSnapshot>> ResetProviderAsync(string providerId, OptionsRevision expectedRevision, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<AIConfigurationSnapshot>();
        return await EditAsync(editor => _configuration.RemoveAsync(editor, providerId, expectedRevision, reset: true, ct));
    }

    /// <summary>
    /// Lists remote models without saving them or probing inference capabilities. Explicitly configured metadata
    /// wins; catalog metadata applies only to official protocol endpoints. Custom aliases remain unknown.
    /// </summary>
    public async Task<Result<IReadOnlyList<AIModelConfiguration>>> DiscoverModelsAsync(string providerId, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<AIModelConfiguration>>();

        IAIProviderLease? lease = null;
        try
        {
            lease = _providers.AcquireProvider(providerId)
                ?? throw new KeyNotFoundException($"Provider '{providerId}' was not found.");
            var setting = _configuration.GetSnapshot().Providers.FirstOrDefault(entry =>
                string.Equals(entry.Configuration.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("This custom provider does not support runtime configuration.");
            var remote = await lease.Provider.FetchRemoteModelsAsync(ct).ConfigureAwait(false);
            return Result.Success(MergeDiscoveredModels(setting.Configuration, remote));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return Result.Failure<IReadOnlyList<AIModelConfiguration>>("The provider request failed."); }
        finally { lease?.Dispose(); }
    }

    /// <summary>
    /// Lists models using unsaved connection settings without publishing a provider or writing configuration.
    /// A supplied API key is used only for this request. If it is empty, <paramref name="useSavedApiKey"/>
    /// explicitly allows the matching saved provider's credential. The transient provider is always disposed.
    /// Cancellation propagates; other failures are returned with captured credentials redacted.
    /// </summary>
    public async Task<Result<IReadOnlyList<AIModelConfiguration>>> DiscoverDraftModelsAsync(
        AIProviderConfiguration configuration, string? apiKey = null, bool useSavedApiKey = false, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<AIModelConfiguration>>();

        try
        {
            ct.ThrowIfCancellationRequested();
            var draft = _configuration.ResolveDraft(configuration, apiKey, useSavedApiKey);
            using var provider = AIConfiguredProviderFactory.Create(
                AIConfiguredProviderFactory.CreateOptions(draft.Configuration, draft.ApiKey), _catalog);
            var remote = await provider.FetchRemoteModelsAsync(ct).ConfigureAwait(false);
            return Result.Success(MergeDiscoveredModels(configuration, remote));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return Result.Failure<IReadOnlyList<AIModelConfiguration>>("Model discovery failed.");
        }
    }

    private IReadOnlyList<AIModelConfiguration> MergeDiscoveredModels(AIProviderConfiguration configuration, IReadOnlyList<AIRemoteModelInfo> remote)
    {
        var configured = configuration.Models.DistinctBy(static model => model.ModelName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static model => model.ModelName, StringComparer.OrdinalIgnoreCase);
        var trustCatalog = AIProviderMetadataPolicy.AllowsBuiltInTemplates(configuration.ProviderType, configuration.BaseUrl);
        return remote.Select(model =>
            {
                var evidence = model.Configuration ?? new AIModelConfiguration
                {
                    ModelName = model.ModelId, DisplayName = model.Metadata?.GetValueOrDefault("DisplayName")
                };
                if (trustCatalog && _catalog.GetModel(model.ModelId) is { } known)
                    evidence = evidence.WithDiscoveredMetadata(AIModelConfiguration.FromModelInfo(known));
                return configured.TryGetValue(model.ModelId, out var existing)
                    ? existing.WithDiscoveredMetadata(evidence) : evidence;
            })
            .DistinctBy(static model => model.ModelName, StringComparer.OrdinalIgnoreCase)
            .OrderBy(static model => model.ModelName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Tests authentication and connectivity using model discovery, without inference billing. Models unsupported
    /// by discovery can be tested explicitly with <see cref="TestModelAsync"/> after configuration.
    /// </summary>
    public async Task<Result> TestProviderAsync(string providerId, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        IAIProviderLease? lease = null;
        try
        {
            lease = _providers.AcquireProvider(providerId)
                ?? throw new KeyNotFoundException($"Provider '{providerId}' was not found.");
            await lease.Provider.FetchRemoteModelsAsync(ct).ConfigureAwait(false);
            return Result.Success();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return Result.Failure("The provider request failed."); }
        finally { lease?.Dispose(); }
    }

    /// <summary>Sends a deliberately small text request to verify one configured model; this may incur usage charges.</summary>
    public async Task<Result> TestModelAsync(string providerId, string modelName, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        IAIProviderLease? lease = null;
        try
        {
            lease = _providers.AcquireProvider(providerId)
                ?? throw new KeyNotFoundException($"Provider '{providerId}' was not found.");
            var client = lease.Provider.GetChatClient(modelName);
            await client.GetResponseAsync(
                [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "Reply with OK.")],
                new Microsoft.Extensions.AI.ChatOptions { MaxOutputTokens = 16 }, ct).ConfigureAwait(false);
            return Result.Success();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return Result.Failure("The provider request failed."); }
        finally { lease?.Dispose(); }
    }

    private Task<Result<AIConfigurationSnapshot>> EditAsync(
        Func<IOptionsEditor<OptionsAIProviders>, Task<AIConfigurationSnapshot>> operation) =>
        _editor is null
            ? Task.FromResult(Result.Failure<AIConfigurationSnapshot>("Provider editing is disabled.", ResultStatus.Forbidden))
            : ExecuteAsync(() => operation(_editor));

    private async Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> operation)
    {
        try { return Result.Success(await operation().ConfigureAwait(false)); }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException) { return Result.Failure<T>("Configuration access denied.", ResultStatus.Forbidden); }
        catch (AIConfigurationWriteException ex)
        {
            return ex.Status switch
            {
                OptionsWriteStatus.Conflict => Result.Failure<T>("AI settings changed. Reload settings before saving.", ResultStatus.Conflict),
                OptionsWriteStatus.Forbidden => Result.Failure<T>("Configuration access denied.", ResultStatus.Forbidden),
                OptionsWriteStatus.ValidationFailed => Result.Failure<T>("Invalid AI provider settings.", ResultStatus.BadRequest),
                _ => Result.Failure<T>("Could not save AI provider settings.")
            };
        }
        catch (AIConfigurationValidationException ex) { return Result.Failure<T>(ex.Message, ResultStatus.BadRequest); }
        catch (Exception) { return Result.Failure<T>("AI configuration operation failed."); }
    }

}
