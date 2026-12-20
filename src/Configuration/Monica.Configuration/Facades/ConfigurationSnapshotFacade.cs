using System.Security.Claims;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.Configuration.Services;
using Monica.Core.Identity;
using Monica.Core.Results;
using Monica.Modules;

namespace Monica.Configuration.Facades;

/// <summary>Shares permission, error and disclosure rules with the configuration workbench.</summary>
internal sealed class ConfigurationSnapshotFacade(
    ConfigurationFacade access,
    ConfigurationSnapshotOptions options,
    ConfigurationSnapshotCoordinator coordinator,
    ConfigurationSnapshotService service,
    IConfigurationSnapshotStore store,
    ICallerPrincipalResolver caller,
    CallerPrincipalScope principals) : IConfigurationSnapshots
{
    public bool ProtectLatest => options.ProtectLatest;

    public Task<Result<ConfigurationSnapshotSummary>> CaptureAsync(string reason, CancellationToken cancellationToken = default) =>
        ExecuteEditAsync(async context =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(reason);
            var scope = await coordinator.SelectAsync(null, cancellationToken);
            return (await coordinator.CaptureAsync(scope, null, context, cancellationToken)).Summary;
        }, reason, null, cancellationToken);

    public Task<Result<IReadOnlyList<ConfigurationSnapshotSummary>>> ListAsync(DateTimeOffset? from = null,
        DateTimeOffset? to = null, string? definitionKey = null, int limit = 100, long? beforeId = null,
        CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => store.ListSnapshotsAsync(from, to, definitionKey, limit, cancellationToken, beforeId),
            ct: cancellationToken);

    public Task<Result<ConfigurationSnapshotDetail>> GetAsync(long snapshotId, CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => service.RequireSnapshotAsync(snapshotId, cancellationToken),
            redact: ConfigurationReadProjection.Snapshot, ct: cancellationToken);

    public Task<Result<ConfigurationSnapshotComparison>> CompareAsync(long originId, long targetId,
        CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => service.CompareAsync(originId, targetId, cancellationToken),
            redact: ConfigurationReadProjection.Comparison, ct: cancellationToken);

    public Task<Result<ConfigurationSnapshotRestorePreview>> PreviewRestoreAsync(long snapshotId,
        CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => service.PreviewRestoreAsync(snapshotId, cancellationToken),
            ConfigurationPermissions.Edit, redact: ConfigurationReadProjection.Rollback, ct: cancellationToken);

    public async Task<Result<ConfigurationSnapshotRestoreResult>> RestoreAsync(ConfigurationSnapshotRestoreRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await ExecuteEditAsync(context => service.RestoreAsync(request, context, cancellationToken),
            request.Reason, committed => committed with
            {
                ApplyResult = ConfigurationReadProjection.Applied(committed.ApplyResult, false),
                Results = committed.Results.Select(ConfigurationReadProjection.Mutation).ToArray()
            }, cancellationToken);
        if (result.Data is { } restored)
        {
            result.Status = ConfigurationFacade.Status(restored.ApplyResult);
            result.Message = restored.ApplyResult.Message;
        }
        return result;
    }

    public Task<Result> DeleteAsync(long snapshotId, CancellationToken cancellationToken = default) =>
        access.WriteAsync(() => service.DeleteSnapshotAsync(snapshotId, cancellationToken), cancellationToken);

    private async Task<Result<T>> ExecuteEditAsync<T>(Func<ConfigurationMutationContext, Task<T>> action,
        string? reason, Func<T, T>? redact, CancellationToken ct)
    {
        var principal = await caller.GetPrincipalAsync(ct);
        using var scope = principals.Use(principal);
        var identity = principal.Identities.FirstOrDefault(candidate => candidate.IsAuthenticated);
        var id = identity?.FindFirst("uid") ?? identity?.FindFirst(ClaimTypes.NameIdentifier) ?? identity?.FindFirst("sub");
        var context = new ConfigurationMutationContext
        {
            ModifierId = id?.Value,
            ModifierName = identity?.FindFirst("nickname")?.Value ?? identity?.Name ?? id?.Value ?? "Anonymous",
            Reason = reason
        };
        return await access.ReadAsync(() => action(context), ConfigurationPermissions.Edit, redact, ct);
    }
}
