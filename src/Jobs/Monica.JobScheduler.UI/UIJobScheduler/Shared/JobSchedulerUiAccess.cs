using Monica.Core.Authorization;
using Monica.Modules;

namespace Monica.JobScheduler.UI.UIJobScheduler.Shared;

/// <summary>
/// Re-evaluates the current Blazor circuit's operational authorization before scheduler data access or mutation.
/// </summary>
internal interface IJobSchedulerUiAccess
{
    /// <summary>
    /// Determines whether the current circuit may use the JobScheduler operational workspace.
    /// </summary>
    Task<bool> IsAuthorizedAsync(CancellationToken cancellationToken = default);

    /// <summary>Rechecks view access and any stricter policy for definition removal and owner retirement.</summary>
    Task<bool> IsDefinitionMaintenanceAuthorizedAsync(CancellationToken cancellationToken = default);
}

internal sealed class JobSchedulerUiAccess(IPermissionAuthorizer authorizer) : IJobSchedulerUiAccess
{
    public async Task<bool> IsAuthorizedAsync(CancellationToken cancellationToken = default) =>
        (await authorizer.AuthorizeAsync(JobSchedulerPermissions.View, ct: cancellationToken)).IsAllowed;

    public async Task<bool> IsDefinitionMaintenanceAuthorizedAsync(CancellationToken cancellationToken = default) =>
        await IsAuthorizedAsync(cancellationToken)
        && (await authorizer.AuthorizeAsync(JobSchedulerPermissions.Maintain, ct: cancellationToken)).IsAllowed;
}
