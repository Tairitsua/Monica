using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Core.ApplicationRoles;
using Monica.Core.ObservableInstance.Models;
using Monica.Modules;
using Monica.ServiceDiscovery.Models;
using Monica.ServiceDiscovery.Services.Support;
using Monica.StateStore.Abstractions;

namespace Monica.ServiceDiscovery.Services;

/// <summary>A single consumer coalesces queued heartbeats. Slow or failed summary writes never delay lease renewal.</summary>
internal sealed class ReplicaPublisher(ReplicaRun run,
    [FromKeyedServices(nameof(ModuleServiceDiscovery))] IStateStore store,
    IServiceProvider services, TimeProvider clock, ILogger<ReplicaPublisher> logger)
{
    private const int ResourceLimit = 128;
    private const int EvidenceLimit = 64;

    internal async Task RunAsync(CancellationToken token)
    {
        await foreach (var registration in run.Pending(token))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var summary = Capture(registration);
                await store.SaveStateAsync(run.Prefix(summary.AppId) + summary.RunId.ToString("N"),
                    summary, token, ReplicaRun.Retention);
                if (run.Publication.PublishedAt is null)
                    logger.LogInformation("Publishing replica evidence for {Scope} {AppId} {InstanceId} {RunId}",
                        summary.Scope, summary.AppId, summary.InstanceId, summary.RunId);
                run.Published(summary.CapturedAt);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                if (!run.Publication.Failed)
                    logger.LogWarning(error, "Replica summary publication failed for run {RunId}", run.Publication.RunId);
                run.Failed();
            }
        }
    }

    internal ReplicaSummary Capture(InstanceState registration)
    {
        var publication = run.Publication;
        var monitor = services.GetService<IExceptionMonitor>();
        var resources = services.GetServices<IRuntimeResourceSource>().SelectMany(source => source.GetResources())
            .Take(ResourceLimit + 1).ToArray();
        var roles = registration.Diagnostics?.RoleHealth;
        var endpoint = services.GetService<IReadinessProbeSource>();
        var probe = endpoint?.Last;
        var truncated = resources.Length > ResourceLimit || roles?.Count > EvidenceLimit || probe?.Entries.Count > EvidenceLimit;
        if (probe is not null)
            probe = probe with { Entries = probe.Entries.OrderBy(entry => entry.Status).Take(EvidenceLimit).ToArray() };
        return new ReplicaSummary(run.Scope, registration.AppId, registration.InstanceId, publication.RunId,
            publication.StartedAt, clock.GetUtcNow(), registration.AssemblyVersion ?? registration.ReleaseVersion,
            resources.Take(ResourceLimit).Select(resource => Project(resource, monitor)).ToArray(),
            roles?.Take(EvidenceLimit).ToArray(), endpoint?.IsMapped == true, probe, truncated);
    }

    private static ReplicaResource Project(RuntimeResource resource, IExceptionMonitor? monitor)
    {
        var window = monitor?.Read(resource.InstanceId, resource.RegistrationId);
        var kind = resource.Kind ?? "Resource";
        var id = kind == "DataChannel" ? resource.InstanceId : resource.ResourceTypeName;
        var key = resource.InstanceKey is null ? $"{kind}:{id}" : $"{kind}:{id}:{resource.InstanceKey}";
        return new ReplicaResource(key, resource.RoleId, resource.State, resource.Health, resource.UpdatedAt,
            resource.LastHeartbeatAt, resource.LastProgressAt, resource.Completed, window?.Total, window?.LastAt,
            resource.Inbound, resource.Outbound) { RetainedExceptions = window?.Retained };
    }
}
