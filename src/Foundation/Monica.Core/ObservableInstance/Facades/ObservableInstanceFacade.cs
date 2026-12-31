using Microsoft.Extensions.Logging;
using Monica.Core.Authorization;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.ObservableInstance.Services;
using Monica.Core.Results;
using Monica.Core.Skills.Annotations;
using Monica.Modules;

namespace Monica.Core.ObservableInstance.Facades;

/// <summary>Authorized, passive queries shared by the instance workbench and diagnostic clients.</summary>
[SkillSource("runtime")]
public sealed class ObservableInstanceFacade(
    IPermissionAuthorizer authorizer,
    IEnumerable<IRuntimeResourceSource> sources,
    ILogger<ObservableInstanceFacade> logger,
    IExceptionMonitor? monitor = null)
{
    /// <summary>Lists current owner-reported state and progress, with both instance and registration identity.</summary>
    [SkillTool(Permission = ObservableInstancePermissions.View)]
    public Task<Result<IReadOnlyList<RuntimeResource>>> CaptureResourcesAsync(CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<RuntimeResource>>(() => Enumerate(cancellationToken).ToArray(), cancellationToken);

    /// <summary>Returns current resources, including those with no evidence. By default only counters are read.</summary>
    /// <param name="cancellationToken">Cancels between resources.</param>
    /// <param name="includeDetails">Select only for the explicit cross-instance exception search.</param>
    public Task<Result<IReadOnlyList<ObservableInstanceSnapshot>>> CaptureAsync(
        CancellationToken cancellationToken = default, bool includeDetails = false) =>
        ReadAsync<IReadOnlyList<ObservableInstanceSnapshot>>(() =>
        {
            var snapshots = new List<ObservableInstanceSnapshot>();
            foreach (var resource in Enumerate(cancellationToken))
                snapshots.Add(Capture(resource, includeDetails));
            return snapshots;
        }, cancellationToken);

    /// <summary>Reads recent exceptions for the inspected registration. A replaced instance requires a refresh.</summary>
    public Task<Result<ObservableInstanceSnapshot>> InspectAsync(ObservableInstanceReference identity,
        CancellationToken cancellationToken = default) =>
        ReadAsync(() => Capture(Resolve(identity, cancellationToken), true), cancellationToken);

    /// <summary>Reads the separately authorized window of logs without a reliable instance identity.</summary>
    public async Task<Result<ExceptionWindow>> GetUnassignedExceptionsAsync(CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(ObservableInstancePermissions.ViewUnassigned, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<ExceptionWindow>();
        cancellationToken.ThrowIfCancellationRequested();
        return monitor is ExceptionMonitor store
            ? Result.Success(store.ReadUnassigned())
            : Result.Failure<ExceptionWindow>("Local exception retention is disabled.");
    }

    /// <summary>Clears the matching registration only. This action preserves lifetime counts and current health.</summary>
    public async Task<Result> ClearInstanceHistoryAsync(ObservableInstanceReference identity,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(ObservableInstancePermissions.ClearHistory, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();
        if (monitor is null) return Result.Failure("Local exception retention is disabled.");
        try
        {
            var resource = Resolve(identity, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            monitor.Clear(resource.InstanceId, resource.RegistrationId);
            return Result.Success();
        }
        catch (OperationCanceledException) { throw; }
        catch (KeyNotFoundException) { return Result.Failure(STALE); }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to clear retained exceptions for {RegistrationId}.", identity.RegistrationId);
            return Result.Failure("Failed to clear retained exceptions.");
        }
    }

    private const string STALE = "The registration is no longer available. Refresh the instance list.";

    private IEnumerable<RuntimeResource> Enumerate(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        foreach (var source in sources)
        foreach (var resource in source.GetResources())
        {
            token.ThrowIfCancellationRequested();
            yield return resource;
        }
    }

    private RuntimeResource Resolve(ObservableInstanceReference identity, CancellationToken token) =>
        Enumerate(token).FirstOrDefault(resource => resource.InstanceId == identity.InstanceId &&
            resource.RegistrationId == identity.RegistrationId) ?? throw new KeyNotFoundException();

    private ObservableInstanceSnapshot Capture(RuntimeResource resource, bool details) =>
        new(resource, monitor?.Read(resource.InstanceId, resource.RegistrationId, details), DateTime.UtcNow);

    private async Task<Result<T>> ReadAsync<T>(Func<T> read, CancellationToken token)
    {
        var decision = await authorizer.AuthorizeAsync(ObservableInstancePermissions.View, ct: token);
        if (!decision.IsAllowed) return decision.ToFailure<T>();
        try { return Result.Success(read()); }
        catch (OperationCanceledException) { throw; }
        catch (KeyNotFoundException) { return Result.Failure<T>(STALE, ResultStatus.NotFound); }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to read runtime resource snapshots.");
            return Result.Failure<T>("Failed to read runtime resources.");
        }
    }
}
