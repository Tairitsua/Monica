using Monica.Core.Authorization;
using Monica.Modules;
using Monica.Core.UI.UISystemInfo.Facades;

namespace Monica.Core.UI.UISystemInfo.State;

/// <summary>
/// Creates explicitly page-owned System Info sessions without extending their disposable lifetime through dependency injection.
/// </summary>
public sealed class SystemInfoPageSessionFactory
{
    private readonly SystemInfoFacadeCalls _calls;
    private readonly TimeProvider? _timeProvider;
    private readonly TimeSpan? _clockInterval;

    /// <summary>Creates a factory backed by the host-local System Info facade.</summary>
    /// <param name="facade">The UI boundary that captures snapshots and requests a host restart.</param>
    /// <param name="authorizer">Evaluates access to the detailed snapshot on each refresh.</param>
    public SystemInfoPageSessionFactory(SystemInfoFacade facade, IPermissionAuthorizer authorizer)
        : this(new SystemInfoFacadeCalls(async () =>
            (await authorizer.AuthorizeAsync(SystemInfoPermissions.ViewSensitive)).IsAllowed
                ? await facade.GetSensitiveSnapshotAsync()
                : await facade.GetSnapshotAsync(), facade.RequestSelfRestartAsync))
    {
    }

    internal SystemInfoPageSessionFactory(
        SystemInfoFacadeCalls calls,
        TimeProvider? timeProvider = null,
        TimeSpan? clockInterval = null)
    {
        _calls = calls;
        _timeProvider = timeProvider;
        _clockInterval = clockInterval;
    }

    /// <summary>Creates a fresh session owned by one rendered page instance.</summary>
    public SystemInfoPageSession Create() => new(_calls, _timeProvider, _clockInterval);
}
