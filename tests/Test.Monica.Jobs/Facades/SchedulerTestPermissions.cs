using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using NSubstitute;

namespace Test.Monica.JobScheduler.Facades;

internal static class SchedulerTestPermissions
{
    internal static IPermissionAuthorizer AllowAll()
    {
        var authorizer = Substitute.For<IPermissionAuthorizer>();
        authorizer.AuthorizeAsync(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(new PermissionDecision(true, PermissionFailureKind.None, null));
        return authorizer;
    }
}
