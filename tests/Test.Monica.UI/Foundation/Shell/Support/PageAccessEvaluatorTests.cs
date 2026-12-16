using Microsoft.AspNetCore.Components;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.UI.Pages;
using Monica.UI.Pages;
using Monica.UI.Shell.Support;
using NSubstitute;
using Xunit;

namespace Test.Monica.UI.Shell.Support;

public sealed class PageAccessEvaluatorTests
{
    [Theory]
    [InlineData(PermissionFailureKind.Unauthenticated, "Unconfigured", PageAccessStatus.Unauthenticated, true)]
    [InlineData(PermissionFailureKind.Forbidden, "Denied", PageAccessStatus.Forbidden, false)]
    public async Task EvaluateRouteAsync_WhenDenied_ShouldDistinguishLoginAndSetup(
        PermissionFailureKind kind, string reason, PageAccessStatus status, bool unconfigured)
    {
        var registry = new PageRegistry();
        ConsoleCategories.Register(registry);
        registry.RegisterPage<TestPage>("protected", "Protected", addToNav: true, requiredPermission: "Test.View");
        registry.Seal();
        var authorizer = Substitute.For<IPermissionAuthorizer>();
        authorizer.AuthorizeAsync("Test.View", null, Arg.Any<CancellationToken>())
            .Returns(new PermissionDecision(false, kind, reason));
        var evaluator = new PageAccessEvaluator(registry, authorizer);
        var ct = TestContext.Current.CancellationToken;
        var access = await evaluator.EvaluateRouteAsync(typeof(TestPage), ct);
        Assert.Equal(status, access.Status);
        Assert.Equal(unconfigured, access.IsUnconfigured);
        Assert.False(await evaluator.IsAuthorizedAsync("/PROTECTED/", ct));
        Assert.False(await evaluator.IsAuthorizedAsync(registry.GetNavItems().Single(), ct));
    }

    [Fact]
    public async Task EvaluateRouteAsync_WhenMultipleAliasesExist_ShouldCheckEveryDistinctPermission()
    {
        var registry = new PageRegistry();
        ConsoleCategories.Register(registry);
        registry.RegisterPage<TestPage>("open", "Open", addToNav: true);
        registry.RegisterPage<TestPage>("a", "A", requiredPermission: "Allowed");
        registry.RegisterPage<TestPage>("b", "B", requiredPermission: "allowed");
        registry.RegisterPage<TestPage>("c", "C", requiredPermission: "Denied");
        registry.Seal();
        var calls = new List<string>();
        var evaluator = new PageAccessEvaluator(registry, TestPagePermissions.Create((name, _) =>
        {
            calls.Add(name);
            return Task.FromResult(name == "Allowed");
        }));
        Assert.Equal(PageAccessStatus.Forbidden, (await evaluator.EvaluateRouteAsync(typeof(TestPage), TestContext.Current.CancellationToken)).Status);
        Assert.Equal(["Allowed", "Denied"], calls);
        calls.Clear();
        var ct = TestContext.Current.CancellationToken;
        Assert.False(await evaluator.IsAuthorizedAsync(registry.GetNavItems().Single(), ct));
        Assert.Equal(["Allowed", "Denied"], calls);
        Assert.False(await evaluator.IsAuthorizedAsync("a", ct));
        Assert.False(await evaluator.IsAuthorizedAsync("open", ct));
    }

    [Fact]
    public async Task EvaluateRouteAsync_WhenCheckFails_ShouldDenyAndPropagateCallerCancellation()
    {
        var registry = new PageRegistry();
        ConsoleCategories.Register(registry);
        registry.RegisterPage<TestPage>("protected", "Protected", requiredPermission: "Missing");
        registry.Seal();
        var evaluator = new PageAccessEvaluator(registry, TestPagePermissions.Create((_, _) => throw new InvalidOperationException()));
        Assert.False(await evaluator.IsAuthorizedAsync("protected", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<OperationCanceledException>(() => evaluator.EvaluateRouteAsync(typeof(TestPage), new CancellationToken(true)));
    }

    [Fact]
    public async Task EvaluateRouteAsync_WhenNotRegistered_ShouldAdmitOnlySystemAndSelectedProductPages()
    {
        var registry = new PageRegistry();
        ConsoleCategories.Register(registry);
        registry.AddHostPageAssembly(typeof(TestPage).Assembly);
        registry.Seal();
        var evaluator = new PageAccessEvaluator(registry, TestPagePermissions.Create(false));
        var ct = TestContext.Current.CancellationToken;
        foreach (var page in new[] { typeof(TestPage), typeof(ErrorPage), typeof(NotFoundPage) })
            Assert.Equal(PageAccessStatus.Allowed, (await evaluator.EvaluateRouteAsync(page, ct)).Status);
        Assert.Equal(PageAccessStatus.NotFound, (await evaluator.EvaluateRouteAsync(typeof(UISystemInfoPage), ct)).Status);
    }

    private sealed class TestPage : ComponentBase;
}
