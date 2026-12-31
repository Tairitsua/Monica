using Microsoft.Extensions.Logging;
using Monica.Core.Authorization;
using Monica.Core.Results;
using Monica.Modules;
using Monica.ServiceDiscovery.Models;
using Monica.ServiceDiscovery.Services.Support;
using Monica.StateStore.Abstractions;
using Monica.Core.Skills.Annotations;

namespace Monica.ServiceDiscovery.Facades;

/// <summary>Passive, scope-bound replica reads. Requires discovery and observable instance view permissions.
/// Role health and readiness additionally require HealthCheck.View. Never contacts another process.</summary>
[SkillSource("discovery")]
public sealed class ReplicaDiagnosticsFacade
{
    private const int HistoryLimit = 64;
    private readonly IPermissionAuthorizer _authorizer;
    private readonly IPermissionCatalog _permissions;
    private readonly ReplicaRun _run;
    private readonly IStateStore _store;
    private readonly TimeProvider _clock;
    private readonly ILogger<ReplicaDiagnosticsFacade> _logger;

    internal ReplicaDiagnosticsFacade(IPermissionAuthorizer authorizer, IPermissionCatalog permissions,
        ReplicaRun run, IStateStore store, TimeProvider clock, ILogger<ReplicaDiagnosticsFacade> logger) =>
        (_authorizer, _permissions, _run, _store, _clock, _logger) = (authorizer, permissions, run, store, clock, logger);

    /// <summary>Checks navigation availability. Every read checks access again.</summary>
    public async Task<bool> CanReadAsync(CancellationToken token = default) =>
        (await _authorizer.AuthorizeAsync(ServiceDiscoveryPermissions.View, ct: token)).IsAllowed &&
        (await _authorizer.AuthorizeAsync(ObservableInstancePermissions.View, ct: token)).IsAllowed;

    /// <summary>Reads the requested full run IDs in one application. An empty collection reads nothing.
    /// Only an explicit history request scans keys. History reads at most 64 additional payloads.</summary>
    [SkillTool(Permission = ServiceDiscoveryPermissions.View)]
    public async Task<Result<ReplicaSummaries>> ReadAsync(string appId, IReadOnlyCollection<Guid> runIds,
        bool includeHistory = false, CancellationToken cancellationToken = default)
    {
        var discovery = await _authorizer.AuthorizeAsync(ServiceDiscoveryPermissions.View, ct: cancellationToken);
        if (!discovery.IsAllowed) return discovery.ToFailure<ReplicaSummaries>();
        var instances = await _authorizer.AuthorizeAsync(ObservableInstancePermissions.View, ct: cancellationToken);
        if (!instances.IsAllowed) return instances.ToFailure<ReplicaSummaries>();
        var health = _permissions.TryGet(HealthCheckPermissions.View, out _) &&
            (await _authorizer.AuthorizeAsync(HealthCheckPermissions.View, ct: cancellationToken)).IsAllowed;
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        var prefix = _run.Prefix(appId);
        var keys = runIds.Select(id => prefix + id.ToString("N")).ToHashSet(StringComparer.Ordinal);
        var truncated = false;
        try
        {
            if (includeHistory)
            {
                var retained = await _store.ScanKeysAsync(prefix + "*", cancellationToken);
                var budget = HistoryLimit;
                foreach (var key in retained.OrderDescending(StringComparer.Ordinal))
                {
                    if (!key.StartsWith(prefix, StringComparison.Ordinal) ||
                        !Guid.TryParseExact(key.AsSpan(prefix.Length), "N", out _) || keys.Contains(key)) continue;
                    if (budget-- == 0) { truncated = true; break; }
                    keys.Add(key);
                }
            }

            List<ReplicaSummary> runs = [];
            var cutoff = _clock.GetUtcNow() - ReplicaRun.Retention;
            foreach (var batch in keys.Chunk(64))
            {
                var values = await _store.GetBulkStateAsync<ReplicaSummary>(batch, cancellationToken: cancellationToken);
                foreach (var key in batch)
                {
                    if (values.GetValueOrDefault(key) is not { } summary || summary.Scope != _run.Scope ||
                        summary.AppId != appId || key != prefix + summary.RunId.ToString("N") || summary.CapturedAt <= cutoff)
                        continue;
                    runs.Add(summary with
                    {
                        Resources = summary.Resources.ToArray(),
                        Roles = health ? summary.Roles?.ToArray() : null,
                        HasReadinessEndpoint = health ? summary.HasReadinessEndpoint : null,
                        Readiness = health && summary.Readiness is { } probe ? probe with { Entries = probe.Entries.ToArray() } : null
                    });
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return Result.Success(new ReplicaSummaries(runs.OrderByDescending(item => item.CapturedAt).ToArray(), truncated));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogWarning(error, "Could not read replica summaries for {AppId}", appId);
            return Result.Failure<ReplicaSummaries>("Replica summary read failed.");
        }
    }
}
