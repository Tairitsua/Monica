using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Monica.Core.Identity;
using Monica.UI.Shell.Support;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Monica.UI.Authorization;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using NSubstitute;

namespace Test.Monica.UI.Shell.Support;

internal static class TestPagePermissions
{
    public static void AddPagePermissions(this IServiceCollection services)
    {
        var catalog = Substitute.For<IPermissionCatalog>();
        catalog.GetPolicy(Arg.Any<string>()).Returns(call => new PermissionPolicySnapshot(
            call.Arg<string>(), PermissionRuleKind.AllowAnonymous, "test", PermissionResourceMode.None,
            null, null, "test", "test", PermissionScope.Operational, PermissionEffect.Read, PermissionTraits.None));
        services.AddSingleton(catalog);
        services.AddSingleton(Create());
        services.AddSingleton(Substitute.For<AuthenticationStateProvider>());
        services.AddScoped<PermissionViewState>();
    }

    public static PageAccessEvaluator Evaluator(IPageCatalog pages, IPermissionAuthorizer authorizer) =>
        new(pages, authorizer, new DefaultAuthorizationPolicyProvider(Options.Create(new AuthorizationOptions())),
            Substitute.For<IAuthorizationService>(), Substitute.For<ICallerPrincipalResolver>());

    public static IPermissionAuthorizer Create(bool allowed = true) =>
        Create((_, _) => Task.FromResult(allowed));

    public static IPermissionAuthorizer Create(Func<string, CancellationToken, Task<bool>> check)
    {
        var authorizer = Substitute.For<IPermissionAuthorizer>();
        authorizer.AuthorizeAsync(Arg.Any<string>(), null, Arg.Any<CancellationToken>()).Returns(async call =>
            await check(call.ArgAt<string>(0), call.ArgAt<CancellationToken>(2))
                ? new PermissionDecision(true, PermissionFailureKind.None, null)
                : new PermissionDecision(false, PermissionFailureKind.Forbidden, "Forbidden"));
        return authorizer;
    }
}
