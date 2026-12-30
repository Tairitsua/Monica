using Monica.AI.Skills.Internal;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Monica.AI.Abstractions;
using Monica.Core.Configuration;
using Monica.AI.Configuration.Models;
using Monica.AI.Providers;
using Monica.AI.Services;
using Monica.Modules;

namespace Monica.AI.Configuration.Services;

/// <summary>Owns settings precedence, credential protection, validation, and revision-checked mutations.</summary>
internal sealed class AIConfigurationService(
    IOptionsMonitor<OptionsAIProviders> monitor,
    IEnumerable<AIProviderDefinition> definitions,
    AIModelCatalog catalog,
    IDataProtectionProvider dataProtection,
    IOptions<ModuleAIOption> moduleOptions,
    IEnumerable<IAIProvider>? customProviders = null)
{
    private readonly ValidatedDefaults _defaults = LoadDefaults(definitions, catalog, moduleOptions.Value.ConfigurationValidationMode);
    private readonly IReadOnlyList<IAIProvider> _customProviders = customProviders?.ToArray() ?? [];
    private readonly Lock _gate = new();
    private ValidatedSettings _current = ValidateSettings(
        moduleOptions.Value.EnableProviderEditing ? monitor.CurrentValue : new(), moduleOptions.Value.ConfigurationValidationMode, 0);

    // Keep in-flight generations alive in the registry. A monitor change only affects subsequent acquisitions.
    private ValidatedSettings Current
    {
        get
        {
            lock (_gate)
            {
                if (moduleOptions.Value.EnableProviderEditing && monitor.CurrentValue is { } next && !ReferenceEquals(next, _current.Source))
                    _current = HasSameSettings(_current.Source, next)
                        ? _current with { Source = next }
                        : ValidateSettings(next, moduleOptions.Value.ConfigurationValidationMode, _current.Generation + 1);
                return _current;
            }
        }
    }

    // Reloading a sibling section also rebinds this monitor. Record equality alone compares lists by reference.
    private static bool HasSameSettings(OptionsAIProviders current, OptionsAIProviders next)
    {
        if (current.Providers.Count != next.Providers.Count || !current.KeyOverrides.SequenceEqual(next.KeyOverrides))
            return false;
        foreach (var (provider, other) in current.Providers.Zip(next.Providers))
        {
            if (provider with { Models = other.Models } != other || provider.Models.Count != other.Models.Count)
                return false;
            foreach (var (model, candidate) in provider.Models.Zip(other.Models))
                if (model with { ReasoningLevels = candidate.ReasoningLevels } != candidate ||
                    !model.ReasoningLevels.SequenceEqual(candidate.ReasoningLevels))
                    return false;
        }
        return true;
    }

    public long CurrentRevision => Current.Generation;

    public string Redact(string message)
    {
        foreach (var key in Resolve().Providers.Select(static provider => provider.ApiKey).Where(static key => !string.IsNullOrWhiteSpace(key)))
        {
            message = message.Replace(key!, "[redacted]", StringComparison.Ordinal);
        }

        return message;
    }

    public AIConfigurationSnapshot GetSnapshot()
    {
        var active = Current;
        return ProjectSnapshot(active, active);
    }

    public async Task<AIConfigurationSnapshot> ReadAsync(IOptionsEditor<OptionsAIProviders> editor, CancellationToken ct)
    {
        var draft = await editor.ReadAsync(ct).ConfigureAwait(false);
        var active = Current;
        var settings = ValidateSettings(draft.Value, moduleOptions.Value.ConfigurationValidationMode, active.Generation);
        return ProjectSnapshot(settings, active) with { EditRevision = draft.Revision };
    }

    public EffectiveAIConfiguration Resolve()
    {
        var settings = Current;
        var overrides = settings.Providers;
        var ids = _defaults.Providers.Keys.Concat(overrides.Keys).Distinct(StringComparer.OrdinalIgnoreCase);
        var providers = new List<ResolvedAIProvider>();
        foreach (var id in ids)
        {
            _defaults.Providers.TryGetValue(id, out var baseline);
            overrides.TryGetValue(id, out var persisted);
            var configuration = persisted ?? baseline!.Configuration;
            string? apiKey;
            string? credentialError = null;
            try
            {
                apiKey = settings.Keys.TryGetValue(id, out var credential)
                    ? credential.ProtectedApiKey is { } key ? GetProtector(id).Unprotect(key) : null
                    : baseline?.ApiKey;
            }
            catch (CryptographicException)
            {
                apiKey = null;
                credentialError = "The stored API key cannot be decrypted by this host. Restore the data-protection key ring or enter the API key again.";
            }

            // A persisted override replaces a code default entirely, so its own validation outcome applies.
            var validationErrors = persisted is not null
                ? settings.ValidationErrors.GetValueOrDefault(id, [])
                : _defaults.ValidationErrors.GetValueOrDefault(id, []);
            providers.Add(new ResolvedAIProvider(configuration, apiKey, credentialError, validationErrors));
        }

        return new EffectiveAIConfiguration(settings.Generation, providers);
    }

    internal ResolvedAIProvider ResolveDraft(AIProviderConfiguration draft, string? apiKey, bool useSavedApiKey)
    {
        ArgumentNullException.ThrowIfNull(draft);
        // Discovery needs connection settings only; unfinished model edits must not block listing models.
        var connection = Normalize(draft with { ProviderId = string.IsNullOrWhiteSpace(draft.ProviderId) ? "draft" : draft.ProviderId,
            Models = [], DefaultModel = null });
        ValidateConfiguration(connection);
        if (string.IsNullOrEmpty(apiKey) && useSavedApiKey)
        {
            var existing = Resolve().Providers.FirstOrDefault(provider => SameId(provider.Configuration.ProviderId, draft.ProviderId))
                ?? throw new KeyNotFoundException("The saved provider credential was not found.");
            if (existing.CredentialError is { } error) throw new InvalidOperationException(error);
            apiKey = existing.ApiKey;
        }
        if (string.IsNullOrWhiteSpace(apiKey)) throw new ArgumentException("Enter an API key before fetching available models.");
        return new ResolvedAIProvider(connection, apiKey, null, []);
    }

    public Task<AIConfigurationSnapshot> UpsertAsync(
        IOptionsEditor<OptionsAIProviders> editor,
        AIProviderConfiguration configuration,
        string? apiKey,
        bool clearApiKey,
        OptionsRevision expectedRevision,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var normalized = Normalize(configuration);
        ValidateConfiguration(normalized);
        if (_customProviders.Any(provider => SameId(provider.ProviderId, normalized.ProviderId)))
        {
            throw new InvalidOperationException("This identifier belongs to a host-supplied custom provider and cannot be replaced by runtime settings.");
        }

        if (normalized.IsDefault && _customProviders.Any(static provider => provider.Info.IsValid && provider.Info.IsDefault))
        {
            throw new InvalidOperationException("The host has a custom default provider. Clear its code-defined default before choosing a runtime default.");
        }
        if (clearApiKey && !string.IsNullOrEmpty(apiKey))
        {
            throw new ArgumentException("An API key cannot be supplied and cleared in the same operation.");
        }

        return CommitAsync(editor, expectedRevision, edit =>
        {
            if (normalized.IsDefault)
            {
                // Changing the default also demotes an inherited or persisted default in the same commit.
                var overrides = edit.Value.Providers.ToDictionary(provider => provider.ProviderId, StringComparer.OrdinalIgnoreCase);
                var inherited = _defaults.Providers.Values.Select(provider => provider.Configuration)
                    .Where(provider => !overrides.ContainsKey(provider.ProviderId));
                foreach (var previous in overrides.Values.Concat(inherited).Where(provider =>
                    provider.IsDefault && !SameId(provider.ProviderId, normalized.ProviderId)))
                {
                    if (overrides.ContainsKey(previous.ProviderId))
                        edit.UpdateItem(o => o.Providers, previous.ProviderId, item => item.Set(p => p.IsDefault, false));
                    else
                        edit.AddIfMissing(o => o.Providers, previous with { IsDefault = false });
                }
            }

            edit.UpsertItem(o => o.Providers, normalized);
            if (clearApiKey || !string.IsNullOrEmpty(apiKey))
                edit.UpsertItem(o => o.KeyOverrides, new AIProviderCredential
                {
                    ProviderId = normalized.ProviderId,
                    ProtectedApiKey = clearApiKey ? null : GetProtector(normalized.ProviderId).Protect(apiKey!)
                });
        }, $"Save AI provider {normalized.ProviderId}", ct);
    }

    public Task<AIConfigurationSnapshot> RemoveAsync(IOptionsEditor<OptionsAIProviders> editor,
        string providerId, OptionsRevision expectedRevision, bool reset, CancellationToken ct)
    {
        var codeDefined = _defaults.Providers.TryGetValue(providerId, out var baseline);
        if (reset != codeDefined)
            throw new AIConfigurationValidationException(reset
                ? "Only code-defined providers have a baseline to restore."
                : "Code-defined providers cannot be deleted. Disable the provider or reset its override.");

        return CommitAsync(editor, expectedRevision, edit =>
        {
            if (!reset && !edit.Value.Providers.Any(provider => SameId(provider.ProviderId, providerId)))
                throw new KeyNotFoundException($"Provider '{providerId}' does not exist.");
            if (baseline?.Configuration is { Enabled: true, IsDefault: true }
                && edit.Value.Providers.Any(provider => provider.Enabled && provider.IsDefault && !SameId(provider.ProviderId, providerId)))
                throw new AIConfigurationValidationException("Clear the current default before resetting this provider.");
            edit.RemoveItem(o => o.Providers, providerId);
            edit.RemoveItem(o => o.KeyOverrides, providerId);
        }, reset ? $"Reset AI provider {providerId}" : $"Remove AI provider {providerId}", ct);
    }

    private async Task<AIConfigurationSnapshot> CommitAsync(IOptionsEditor<OptionsAIProviders> editor,
        OptionsRevision expected, Action<IOptionsEdit<OptionsAIProviders>> edit, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var result = await editor.CommitAsync(expected, edit, reason, ct).ConfigureAwait(false);
        try
        {
            return await ReadAsync(editor, ct).ConfigureAwait(false) with
            {
                Warnings = result.NeedsImpactReview() ? [.. result.Warnings, AISettingsEditing.ReviewMessage] : result.Warnings
            };
        }
        catch (Exception)
        {
            // A failed follow-up read cannot undo a committed edit. Require a fresh form before another edit.
            return GetSnapshot() with { Warnings = [.. result.Warnings, "AI settings saved. Reload to see the latest settings."] };
        }
    }

    private AIConfigurationSnapshot ProjectSnapshot(ValidatedSettings settings, ValidatedSettings active)
    {
        var providers = _defaults.Providers.ToDictionary(static entry => entry.Key, entry => new AIProviderSettings
        {
            Configuration = Clone(entry.Value.Configuration), HasApiKey = !string.IsNullOrWhiteSpace(entry.Value.ApiKey), IsCodeDefined = true,
            ValidationErrors = _defaults.ValidationErrors.GetValueOrDefault(entry.Key, [])
        }, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, configuration) in settings.Providers)
        {
            _defaults.Providers.TryGetValue(id, out var baseline);
            providers[id] = new AIProviderSettings
            {
                Configuration = Clone(configuration), IsCodeDefined = baseline is not null, HasOverride = true,
                // Only report active credential availability. Editor drafts may have their ciphertext redacted.
                HasApiKey = active.Keys.TryGetValue(id, out var credential)
                    ? !string.IsNullOrWhiteSpace(credential.ProtectedApiKey) : !string.IsNullOrWhiteSpace(baseline?.ApiKey),
                ValidationErrors = settings.ValidationErrors.GetValueOrDefault(id, [])
            };
        }

        return new AIConfigurationSnapshot
        {
            Revision = settings.Generation,
            Providers = providers.Values.OrderBy(static entry => entry.Configuration.DisplayName ?? entry.Configuration.ProviderId, StringComparer.OrdinalIgnoreCase).ToArray()
        };
    }

    private IDataProtector GetProtector(string providerId) => dataProtection.CreateProtector(
        "Monica.AI.ProviderCredentials.v1", providerId.ToUpperInvariant());

    private static bool SameId(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static AIProviderConfiguration Clone(AIProviderConfiguration configuration) => configuration with
    {
        Models = configuration.Models.Select(static model => model with { ReasoningLevels = model.ReasoningLevels.ToArray() }).ToArray()
    };

    private static AIProviderConfiguration Normalize(AIProviderConfiguration configuration) => Clone(configuration) with
    {
        ProviderId = configuration.ProviderId.Trim(),
        DisplayName = string.IsNullOrWhiteSpace(configuration.DisplayName) ? null : configuration.DisplayName.Trim(),
        BaseUrl = string.IsNullOrWhiteSpace(configuration.BaseUrl) ? null : configuration.BaseUrl.Trim(),
        DefaultModel = string.IsNullOrWhiteSpace(configuration.DefaultModel) ? null : configuration.DefaultModel.Trim(),
        Models = configuration.Models.Select(static model => model with
        {
            ModelName = model.ModelName.Trim(),
            ReasoningLevels = model.ReasoningLevels.Select(static level => level with { Id = level.Id.Trim() }).ToArray()
        }).ToArray()
    };

    private static ValidatedSettings ValidateSettings(OptionsAIProviders document, AIConfigurationValidationMode mode, long generation)
    {
        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var providers = new Dictionary<string, AIProviderConfiguration>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Providers)
        {
            var findings = CollectConfigurationErrors(entry);
            if (findings.Count > 0)
            {
                if (mode == AIConfigurationValidationMode.Throw)
                    throw new ArgumentException(string.Join(" ", findings));
                errors[entry.ProviderId] = findings;
            }
            providers.Add(entry.ProviderId, findings.Count > 0 ? entry with { Enabled = false } : entry);
        }

        return new ValidatedSettings(document, generation, providers,
            (document.KeyOverrides ?? []).ToDictionary(entry => entry.ProviderId, StringComparer.OrdinalIgnoreCase), errors);
    }

    private static ValidatedDefaults LoadDefaults(IEnumerable<AIProviderDefinition> definitions, AIModelCatalog catalog, AIConfigurationValidationMode mode)
    {
        var providers = new Dictionary<string, CodeProvider>(StringComparer.OrdinalIgnoreCase);
        var validationErrors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in definitions)
        {
            var configuration = Normalize(definition.ToConfiguration(catalog));
            var findings = CollectConfigurationErrors(configuration);
            if (findings.Count > 0)
            {
                if (mode == AIConfigurationValidationMode.Throw)
                {
                    throw new ArgumentException(string.Join(" ", findings));
                }

                configuration = configuration with { Enabled = false };
                validationErrors[configuration.ProviderId] = findings;
            }

            if (!providers.TryAdd(configuration.ProviderId, new CodeProvider(configuration, definition.ApiKey)))
            {
                throw new InvalidOperationException($"Duplicate AI provider identifier '{configuration.ProviderId}'.");
            }
        }

        if (providers.Values.Count(static provider => provider.Configuration.Enabled && provider.Configuration.IsDefault) > 1)
        {
            throw new InvalidOperationException("Only one enabled AI provider may be configured as the default.");
        }

        return new ValidatedDefaults(providers, validationErrors);
    }

    private static void ValidateConfiguration(AIProviderConfiguration configuration)
    {
        var findings = CollectConfigurationErrors(configuration);
        if (findings.Count > 0)
        {
            throw new AIConfigurationValidationException(string.Join(" ", findings));
        }
    }

    internal static IReadOnlyList<string> CollectConfigurationErrors(AIProviderConfiguration configuration)
    {
        var findings = new List<string>();
        if (string.IsNullOrWhiteSpace(configuration.ProviderId))
        {
            findings.Add("The provider identifier is required.");
        }
        else if (configuration.ProviderId.Length > 128 || configuration.ProviderId.Any(char.IsControl))
        {
            findings.Add("Provider identifiers must contain at most 128 characters and no control characters.");
        }

        if (configuration.ProviderType is not (EAIProviderType.OpenAI or EAIProviderType.Anthropic))
        {
            findings.Add("Runtime configuration supports OpenAI-compatible and Anthropic providers.");
            return findings;
        }

        if (configuration.TimeoutSeconds is < 1 or > 3600)
        {
            findings.Add("Request timeout must be between 1 and 3600 seconds.");
        }

        if (!Enum.IsDefined(configuration.OpenAIApiMode) || !Enum.IsDefined(configuration.OpenAIProtocolProfile)
            || !Enum.IsDefined(configuration.ResponsesHistoryMode)
            || configuration.PromptCacheRetention is { } retention && !Enum.IsDefined(retention))
        {
            findings.Add("The provider has an unsupported API mode, protocol profile, history mode, or cache-retention setting.");
        }

        if (configuration.BaseUrl is { } baseUrl
            && (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo)
                || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)))
        {
            findings.Add("The provider endpoint must be an absolute HTTP(S) URL without embedded credentials, query, or fragment.");
        }

        if (configuration.Models.Select(static model => model.ModelName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != configuration.Models.Count)
        {
            findings.Add("Model identifiers must be unique within a provider.");
        }

        foreach (var model in configuration.Models)
        {
            CollectModelError(configuration, model, findings);
        }

        if (configuration.DefaultModel is { } defaultModel
            && !configuration.Models.Any(model => model.Kind == AIModelKind.Chat && SameId(model.ModelName, defaultModel)))
        {
            findings.Add("The default model must be a configured chat model belonging to this provider.");
        }

        return findings;
    }

    private static void CollectModelError(AIProviderConfiguration configuration, AIModelConfiguration model, List<string> findings)
    {
        if (string.IsNullOrWhiteSpace(model.ModelName))
        {
            findings.Add("Every model requires a name.");
            return;
        }

        if (!Enum.IsDefined(model.Kind))
        {
            findings.Add($"Model '{model.ModelName}' has an unsupported model kind.");
            return;
        }

        if (model.ContextWindow is <= 0 || model.MaxOutputTokens is <= 0 || model.EmbeddingDimensions is <= 0
            || model.ContextWindow is { } context && model.MaxOutputTokens is { } output && output >= context)
        {
            findings.Add($"Model '{model.ModelName}' needs positive capacities and an output budget smaller than its context window.");
        }

        if (model.ReasoningLevels.Select(static level => level.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != model.ReasoningLevels.Count
            || model.ReasoningLevels.Any(static level => string.IsNullOrWhiteSpace(level.Id) || level.BudgetTokens is <= 0))
        {
            findings.Add($"Model '{model.ModelName}' has invalid or duplicate reasoning levels.");
        }

        if (model.SupportsReasoning == false && model.ReasoningLevels.Count > 0)
        {
            findings.Add($"Model '{model.ModelName}' cannot declare reasoning levels while reasoning support is disabled.");
        }

        foreach (var level in model.ReasoningLevels.Where(static level => level.BudgetTokens is not null))
        {
            if (configuration.ProviderType == EAIProviderType.OpenAI)
            {
                findings.Add("OpenAI-compatible model configuration supports reasoning effort but has no standard thinking-token budget field.");
                break;
            }

            if (level.BudgetTokens < 1024 || model.MaxOutputTokens is { } maximum && level.BudgetTokens >= maximum
                || string.Equals(level.ProviderValue, "none", StringComparison.OrdinalIgnoreCase))
            {
                findings.Add($"Model '{model.ModelName}' requires a thinking budget of at least 1024, below its maximum output budget, with reasoning enabled.");
                break;
            }
        }

        if (model.DefaultReasoningLevel is { } selected
            && !model.ReasoningLevels.Any(level => SameId(level.Id, selected)))
        {
            findings.Add($"Model '{model.ModelName}' has a default reasoning level that is not configured.");
        }
    }

    private sealed record CodeProvider(AIProviderConfiguration Configuration, string? ApiKey);
    private sealed record ValidatedDefaults(
        IReadOnlyDictionary<string, CodeProvider> Providers,
        IReadOnlyDictionary<string, IReadOnlyList<string>> ValidationErrors);
    private sealed record ValidatedSettings(
        OptionsAIProviders Source, long Generation,
        IReadOnlyDictionary<string, AIProviderConfiguration> Providers,
        IReadOnlyDictionary<string, AIProviderCredential> Keys,
        IReadOnlyDictionary<string, IReadOnlyList<string>> ValidationErrors);
}

internal sealed record EffectiveAIConfiguration(long Revision, IReadOnlyList<ResolvedAIProvider> Providers);
internal sealed record ResolvedAIProvider(
    AIProviderConfiguration Configuration,
    string? ApiKey,
    string? CredentialError,
    IReadOnlyList<string> ValidationErrors);

/// <summary>Contains only findings from the provider settings validator.</summary>
internal sealed class AIConfigurationValidationException(string message) : ArgumentException(message);
