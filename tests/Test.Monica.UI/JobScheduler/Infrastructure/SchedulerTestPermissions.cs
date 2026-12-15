using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Modules;
using Monica.UI.Authorization;
using NSubstitute;

namespace Test.Monica.JobScheduler.UI.Infrastructure;

/// <summary>Controls caller changes and resource decisions independently of asynchronous store seams.</summary>
internal sealed class SchedulerTestPermissions : AuthenticationStateProvider
{
    internal IPermissionAuthorizer Authorizer { get; } = Substitute.For<IPermissionAuthorizer>();
    internal IPermissionCatalog Catalog { get; } = Substitute.For<IPermissionCatalog>();
    internal PermissionViewState View { get; }
    internal bool RequireTargets { get; set; }
    internal Func<string, JobAuthorizationResource?, bool> Allow { get; set; } = (_, _) => true;

    internal SchedulerTestPermissions(Func<CancellationToken, Task<bool>>? checkView = null)
    {
        Catalog.GetPolicy(Arg.Any<string>()).Returns(call => new PermissionPolicySnapshot(
            call.Arg<string>(), PermissionRuleKind.AllowAnonymous, "test",
            call.Arg<string>() == JobSchedulerPermissions.View ? PermissionResourceMode.None :
                RequireTargets ? PermissionResourceMode.Required : PermissionResourceMode.Supported,
            call.Arg<string>() == JobSchedulerPermissions.View ? null : typeof(JobAuthorizationResource),
            null, "test", JobSchedulerPermissions.Group,
            PermissionScope.Operational, PermissionEffect.Read, PermissionTraits.None));
        Authorizer.AuthorizeAsync(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var permission = call.ArgAt<string>(0);
                var allowed = (permission != JobSchedulerPermissions.View || checkView is null ||
                    await checkView(call.ArgAt<CancellationToken>(2))) && Allow(permission, call.ArgAt<object?>(1) as JobAuthorizationResource);
                return allowed ? new PermissionDecision(true, PermissionFailureKind.None, null)
                    : new PermissionDecision(false, PermissionFailureKind.Forbidden, "DemoReadOnly");
            });
        View = new PermissionViewState(Authorizer, Catalog);
    }

    public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
        Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));

    internal void ChangeCaller(Func<string, JobAuthorizationResource?, bool> allow)
    {
        Allow = allow;
        NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
    }
}
