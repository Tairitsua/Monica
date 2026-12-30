using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authorization;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Authority.Authorization;

public sealed class AuthorizationRegistrationTests
{
    [Theory]
    [InlineData("Read", true)]
    [InlineData("read", false)]
    [InlineData(" Read ", false)]
    [InlineData("1", false)]
    public async Task RequireGrant_UsesAnExactNamedClaimOnAnAuthenticatedIdentity(string grant, bool allowed)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var application = await new PermissionFactory().CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("permission", grant)], "test"));
        principal.AddIdentity(new ClaimsIdentity([new Claim("permission", "Write")]));
        var authorizer = scope.Resolve<IPermissionAuthorizer>();
        Assert.Equal(allowed, (await authorizer.AuthorizeAsync(principal, "Read", ct: ct)).IsAllowed);
        Assert.False((await authorizer.AuthorizeAsync(principal, "Write", ct: ct)).IsAllowed);
    }

    private sealed class ClaimGrantHandler : AuthorizationHandler<PermissionGrantRequirement>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionGrantRequirement requirement)
        {
            var permission = requirement.Permission;
            if (permission.Scope == PermissionScope.Application &&
                context.User.Identities.Any(i => i.IsAuthenticated && i.HasClaim("permission", permission.Name)))
                context.Succeed(requirement);
            return Task.CompletedTask;
        }
    }

    private sealed class PermissionFactory : MonicaTestApplicationFactory<AuthorizationRegistrationTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.Authority");

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(options =>
            {
                options.AddPermissions("Test", PermissionScope.Application, p =>
                {
                    p.Read("Read");
                    p.Write("Write");
                });
                options.ForApplication().RequireGrant();
            }).ConfigureServices(context => context.Services.AddSingleton<IAuthorizationHandler, ClaimGrantHandler>());
        }
    }
}
