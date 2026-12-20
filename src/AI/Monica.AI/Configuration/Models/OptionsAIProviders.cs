using System.ComponentModel.DataAnnotations;
using Monica.AI.Configuration.Services;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.Core.Modularity.Annotations;

namespace Monica.AI.Configuration.Models;

/// <summary>
/// Managed provider overrides. Code registrations remain the baseline. Providers and protected keys share
/// the same revision but are patched independently so ordinary model edits never replace a hidden credential.
/// </summary>
[ExcludeFromBusinessTypeDiscovery]
[Configuration("AI:Settings", DefinitionKey = "Monica.AI.Providers", DisplayName = "AI providers",
    ReloadBehavior = ConfigurationReloadBehavior.OnlineReloadable)]
public sealed class OptionsAIProviders : IValidatableObject
{
    /// <summary>Complete overrides, each including its own model catalog.</summary>
    public List<AIProviderConfiguration> Providers { get; set; } = [];

    /// <summary>Protected overrides keyed by provider. Absent entries inherit the host credential.</summary>
    public List<AIProviderCredential> KeyOverrides { get; set; } = [];

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Providers.Count(provider => provider.Enabled && provider.IsDefault) > 1)
            yield return new ValidationResult("Only one enabled provider may be the default.", [nameof(Providers)]);
        foreach (var provider in Providers)
            foreach (var finding in AIConfigurationService.CollectConfigurationErrors(provider))
                yield return new ValidationResult(finding, [nameof(Providers)]);
        foreach (var credential in KeyOverrides)
            if (!Providers.Any(provider => string.Equals(provider.ProviderId, credential.ProviderId, StringComparison.OrdinalIgnoreCase)))
                yield return new ValidationResult("An AI credential requires a matching provider override.", [nameof(KeyOverrides)]);
    }
}

/// <summary>One protected credential override. Use the AI workbench to supply a plaintext key.</summary>
public sealed record AIProviderCredential
{
    /// <summary>Identity of the provider that owns this protected key.</summary>
    [Required, OptionSetting(IsListItemKey = true)]
    public required string ProviderId { get; init; }

    /// <summary>Data Protection ciphertext. A null value explicitly clears the key, including its code fallback.</summary>
    [OptionSetting(IsSensitive = true)]
    public string? ProtectedApiKey { get; init; }
}
