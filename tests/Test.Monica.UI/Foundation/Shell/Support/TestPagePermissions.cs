using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using NSubstitute;

namespace Test.Monica.UI.Shell.Support;

internal static class TestPagePermissions
{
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
