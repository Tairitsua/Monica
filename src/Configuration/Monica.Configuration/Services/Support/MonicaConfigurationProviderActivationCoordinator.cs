using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Abstractions.Internal;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Metrics;
using Monica.Configuration.Models;
using Monica.Configuration.Projection;
using Monica.Modules;

namespace Monica.Configuration.Services.Support;

/// <summary>Publishes and seeds at most once per host, before loading the runtime projection.</summary>
internal sealed class MonicaConfigurationProviderActivationCoordinator(
    IServiceProvider services,
    MonicaConfigurationProviderAccessor accessor,
    IConfigurationDefinitionRegistry registry,
    IConfigurationStore store,
    ConfigurationPublisherIdentityProvider publisher,
    ConfigurationRuntimeContext runtime,
    ConfigurationEffectiveValueSeedFactory seedFactory,
    ConfigurationTargetReader targets,
    ConfigurationValidator validator,
    ConfigurationObjectMaterializer materializer,
    IConfigurationReloadCoordinator reload,
    ConfigurationMetricsRecorder metrics,
    IOptions<ModuleConfigurationOption> options,
    ILogger<MonicaConfigurationProviderActivationCoordinator> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _activated;

    internal static bool ShouldActivate(IConfigurationDefinitionRegistry definitions, IServiceProvider services) =>
        definitions.GetAll().Any(definition => definition.Kind == ConfigurationKind.Managed)
        || services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IConfigurationStore));

    internal async Task ActivateAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_activated) return;
            await metrics.MeasureStartupStageAsync(ConfigurationStartupStage.ProviderActivation,
                () => ActivateCoreAsync(cancellationToken));
            _activated = true;
        }
        finally { _gate.Release(); }
    }

    private async Task ActivateCoreAsync(CancellationToken ct)
    {
        var definitions = registry.GetAll();
        var managed = definitions.Where(definition => definition.Kind == ConfigurationKind.Managed).ToArray();
        var documents = await targets.ReadAsync(managed, ct);
        var seeds = new List<ConfigurationEffectiveValueSeed>();
        var candidateSnapshot = targets.CaptureRuntime();
        var issues = new List<ConfigurationValidationIssue>();
        var mustStop = false;
        var failFast = options.Value.RuntimeValidationBehavior == ConfigurationRuntimeValidationBehavior.FailFast;
        metrics.MeasureStartupStage(ConfigurationStartupStage.RuntimeValidation, () =>
        {
            foreach (var target in documents.Values)
            {
                var definition = target.Definition;
                var rawJson = target.RawJson;
                var missing = rawJson is null;
                if (missing && runtime.AutonomousWork && target.Source is null)
                {
                    rawJson = seedFactory.CreateSeedJson(definition);
                    seeds.Add(new(definition, rawJson));
                }

                using var candidate = (ConfigurationRoot)ConfigurationTargetReader.CreateCandidate(target, rawJson, candidateSnapshot);
                var instance = materializer.Materialize(definition, candidate);
                var findings = validator.Validate(instance);
                issues.AddRange(findings);
                mustStop |= findings.Count > 0 && (failFast
                    || missing && (!runtime.AutonomousWork || target.Source is null && seedFactory.HasProvisioningSeed(definition)));
            }
            return true;
        });
        var report = new ConfigurationValidationReport { Issues = issues };
        if (mustStop) throw new ConfigurationRuntimeValidationException(report);
        if (!report.IsValid)
            logger.LogWarning("{ConfigurationRuntimeValidationDiagnostic}", ConfigurationRuntimeValidationMessageFormatter.FormatDiagnosticReport(report));

        if (runtime.AutonomousWork)
        {
            await metrics.MeasureStartupStageAsync(ConfigurationStartupStage.MetadataPublication,
                () => store.PublishAsync(ConfigurationDefinitionPublicationBatch.Create(publisher.GetIdentity(), definitions), ct));
            await store.EnsureCreatedAsync(seeds, ct);
        }
        accessor.ServiceProvider = services;
        await metrics.MeasureStartupStageAsync(ConfigurationStartupStage.ProjectionReload, () => reload.ReloadMonicaProjectionAsync(ct));
    }
}
