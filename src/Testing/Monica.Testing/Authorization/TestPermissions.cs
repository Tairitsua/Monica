using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using NSubstitute;

namespace Monica.Testing.Authorization;

/// <summary>Explicit caller decisions for isolated facade tests. Use real host rules for composition tests.</summary>
public static class TestPermissions
{
    /// <summary>Grants every call in an isolated test whose subject is independent of authorization.</summary>
    public static IPermissionAuthorizer AllowAll() => Create(_ => true);

    /// <summary>Re-evaluates the supplied predicate on every operation, including repeated calls in the same scope.</summary>
    public static IPermissionAuthorizer Create(Func<string, bool> allow)
    {
        var authorizer = Substitute.For<IPermissionAuthorizer>();
        authorizer.AuthorizeAsync(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                return Task.FromResult(allow(call.ArgAt<string>(0))
                    ? new PermissionDecision(true, PermissionFailureKind.None, null)
                    : new PermissionDecision(false, PermissionFailureKind.Forbidden, "Denied"));
            });
        authorizer.AuthorizeAsync(Arg.Any<System.Security.Claims.ClaimsPrincipal>(), Arg.Any<string>(), Arg.Any<object?>(),
                Arg.Any<CancellationToken>())
            .Returns(call => authorizer.AuthorizeAsync(call.ArgAt<string>(1), call[2], call.Arg<CancellationToken>()));
        return authorizer;
    }
}
