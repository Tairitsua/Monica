using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Monica.Authority.Authorization.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Authority.Authorization;

public sealed class AuthorizationRegistrationTests
{
    [Fact]
    public async Task AddAuthorization_WithPermissionEnum_ShouldComposeAndEnforceDeclaredBits()
    {
        await using var application = await new PermissionFactory()
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var checker = application.Services.GetRequiredService<IPermissionBitChecker<Permission>>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("permissions", checker.ToPermissionBits([Permission.Read]))], "test"));

        Assert.Equal("00", checker.ToPermissionBits([]));
        Assert.Equal("01", checker.ToPermissionBits([Permission.Write, Permission.Write]));
        Assert.Equal("11", checker.GetAdminPermissionBits());
        Assert.True(checker.IsGranted(principal, Permission.Read));
        Assert.False(checker.IsGranted(principal, Permission.Write));
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        var authorizer = scope.Resolve<IPermissionAuthorizer>();
        Assert.True((await authorizer.AuthorizeAsync(principal, "Read", ct: TestContext.Current.CancellationToken)).IsAllowed);
        Assert.False((await authorizer.AuthorizeAsync(principal, "Write", ct: TestContext.Current.CancellationToken)).IsAllowed);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("Read, Read")]
    [InlineData(" Read ")]
    public async Task Grant_WhenPermissionIsNotAnExactMemberName_ShouldNotInterpretItAsABit(string name)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var application = await new PermissionFactory().CreateAsync(cancellationToken: ct);
        var checker = application.Services.GetRequiredService<IPermissionBitChecker<Permission>>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([checker.ToClaim([Permission.Read])], "test"));
        await using var scope = application.CreateScope(ct);

        Assert.False((await scope.Resolve<IPermissionAuthorizer>().AuthorizeAsync(principal, name, ct: ct)).IsAllowed);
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
                    p.Read("1");
                    p.Read("Read, Read");
                    p.Read(" Read ");
                });
                options.ForApplication().RequireGrant();
            }).AddPermissionBits<Permission>("permissions");
        }
    }

    public enum Permission
    {
        None,
        Read,
        Write
    }
}
