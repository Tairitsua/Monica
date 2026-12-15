using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.Results;

namespace Monica.Core.ObservableInstance.Facades;

/// <summary>
/// Facade wrapper for observable instance queries and maintenance operations.
/// </summary>
public sealed class ObservableInstanceFacade(
    IPermissionAuthorizer authorizer,
    IObservableInstanceRegistry observableInstanceRegistry,
    ILogger<ObservableInstanceFacade> logger)
{
    private const string InstanceNotFoundMessage = "Observable instance was not found.";
    private readonly IObservableInstanceRegistry _registry = observableInstanceRegistry;

    /// <summary>
    /// Reads the current registry membership once and captures every tracker independently.
    /// A concurrent unregister is omitted; this is not a globally atomic multi-tracker transaction.
    /// </summary>
    /// <param name="cancellationToken">Cancels before the read and between tracker captures.</param>
    /// <returns>Detached instance evidence, or a read failure.</returns>
    public async Task<Result<IReadOnlyList<ObservableInstanceSnapshot>>> CaptureAsync(CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(ObservableInstancePermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<ObservableInstanceSnapshot>>();

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var snapshots = new List<ObservableInstanceSnapshot>();
            foreach (var tracker in _registry.GetAllInstances())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try { snapshots.Add(tracker.CaptureSnapshot(cancellationToken)); }
                catch (ObjectDisposedException) { /* A registration was retired after the membership read. */ }
            }
            return Result.Success<IReadOnlyList<ObservableInstanceSnapshot>>(snapshots.AsReadOnly());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to capture observable instances.");
            return Result.Failure<IReadOnlyList<ObservableInstanceSnapshot>>("ObservableInstance operation failed.");
        }
    }

    /// <summary>Clears retained history only when the original registration still owns the ID.</summary>
    /// <param name="identity">The registration identity captured by the caller.</param>
    /// <param name="cancellationToken">Cancels before the clear operation.</param>
    /// <returns>A failure for a missing, retired, or replacement registration.</returns>
    public async Task<Result> ClearInstanceHistoryAsync(ObservableInstanceReference identity, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(ObservableInstancePermissions.ClearHistory, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var tracker = _registry.GetById(identity.InstanceId);
            if (tracker is null || tracker.RegistrationId != identity.RegistrationId)
                return Result.Failure("The captured registration is no longer available. Refresh before clearing history.");
            cancellationToken.ThrowIfCancellationRequested();
            tracker.ClearHistory();
            return Result.Success();
        }
        catch (ObjectDisposedException) { return Result.Failure("The captured registration was retired."); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to clear retained history for captured registration {InstanceId}.", identity.InstanceId);
            return Result.Failure("ObservableInstance operation failed.");
        }
    }

    /// <summary>Reads detached inventory rows without copying retained history.</summary>
    public Task<Result<IReadOnlyList<ObservableInstanceSummary>>> GetAllInstancesAsync() =>
        ReadInventoryAsync(_registry.GetAllInstances);

    /// <summary>Reads one detached inventory row, or null for an unknown registration.</summary>
    public Task<Result<ObservableInstanceSummary?>> GetByIdAsync(string instanceId) =>
        ReadAsync(() => _registry.GetById(instanceId) is { } tracker ? ObservableInstanceSummary.Capture(tracker) : null);

    /// <summary>Reads detached inventory rows by registered type.</summary>
    public Task<Result<IReadOnlyList<ObservableInstanceSummary>>> GetInstancesByTypeAsync(Type type) =>
        ReadInventoryAsync(() => _registry.GetInstancesByType(type));

    /// <summary>Reads detached inventory rows by group.</summary>
    public Task<Result<IReadOnlyList<ObservableInstanceSummary>>> GetInstancesByGroupAsync(string groupId) =>
        ReadInventoryAsync(() => _registry.GetInstancesByGroup(groupId));

    /// <summary>Reads detached inventory rows with exception evidence.</summary>
    public Task<Result<IReadOnlyList<ObservableInstanceSummary>>> GetInstancesWithExceptionsAsync() =>
        ReadInventoryAsync(_registry.GetInstancesWithExceptions);

    private Task<Result<IReadOnlyList<ObservableInstanceSummary>>> ReadInventoryAsync(
        Func<IReadOnlyList<ObservableInstanceTracker>> select) =>
        ReadAsync<IReadOnlyList<ObservableInstanceSummary>>(() => select().Select(ObservableInstanceSummary.Capture).ToArray());

    /// <summary>Captures retained records, optionally restricted to the most recent positive limit.</summary>
    public Task<Result<IReadOnlyList<ObservableStateEntrySnapshot>>> GetInstanceHistoryAsync(string instanceId, int? limit = null) =>
        ReadHistoryAsync(instanceId, tracker => limit is > 0 ? tracker.GetRecentHistory(limit.Value) : tracker.GetHistory());

    /// <summary>Captures retained exception records without exposing live exception objects.</summary>
    public Task<Result<IReadOnlyList<ObservableStateEntrySnapshot>>> GetInstanceExceptionsAsync(string instanceId) =>
        ReadHistoryAsync(instanceId, tracker => tracker.GetExceptions());

    private Task<Result<IReadOnlyList<ObservableStateEntrySnapshot>>> ReadHistoryAsync(string instanceId,
        Func<ObservableInstanceTracker, IReadOnlyList<ObservableStateEntry>> select) =>
        ReadAsync<IReadOnlyList<ObservableStateEntrySnapshot>>(() =>
        {
            var tracker = _registry.GetById(instanceId);
            if (tracker is null) throw new KeyNotFoundException();
            return select(tracker).Select(ObservableStateEntrySnapshot.Capture).ToArray();
        });

    private async Task<Result<T>> ReadAsync<T>(Func<T> read)
    {
        var decision = await authorizer.AuthorizeAsync(ObservableInstancePermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<T>();
        try { return Result.Success(read()); }
        catch (OperationCanceledException) { throw; }
        catch (KeyNotFoundException) { return Result.Failure<T>(InstanceNotFoundMessage, ResultStatus.NotFound); }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to capture observable instance evidence.");
            return Result.Failure<T>("Failed to capture observable instance evidence.");
        }
    }

    /// <summary>Clears the retained history of the current registration by instance ID.</summary>
    public async Task<Result> ClearInstanceHistoryAsync(string instanceId)
    {
        var decision = await authorizer.AuthorizeAsync(ObservableInstancePermissions.ClearHistory);
        if (!decision.IsAllowed) return decision.ToFailure();

        try
        {
            var tracker = _registry.GetById(instanceId);
            if (tracker == null)
            {
                return Result.Failure(InstanceNotFoundMessage);
            }

            tracker.ClearHistory();
            return Result.Success().WithMessage("Observable instance history was cleared.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to clear observable instance history for {InstanceId}.", instanceId);
            return Result.Failure("Failed to clear observable instance history.");
        }
    }
}
