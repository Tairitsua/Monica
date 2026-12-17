using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Identity;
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
        var evaluator = TestPagePermissions.Evaluator(registry, authorizer);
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
        var evaluator = TestPagePermissions.Evaluator(registry, TestPagePermissions.Create((name, _) =>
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
        var evaluator = TestPagePermissions.Evaluator(registry, TestPagePermissions.Create((_, _) => throw new InvalidOperationException()));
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
        var evaluator = TestPagePermissions.Evaluator(registry, TestPagePermissions.Create(false));
        var ct = TestContext.Current.CancellationToken;
        foreach (var page in new[] { typeof(TestPage), typeof(ErrorPage), typeof(NotFoundPage) })
            Assert.Equal(PageAccessStatus.Allowed, (await evaluator.EvaluateRouteAsync(page, ct)).Status);
        Assert.Equal(PageAccessStatus.NotFound, (await evaluator.EvaluateRouteAsync(typeof(UISystemInfoPage), ct)).Status);
    }

    [Theory]
    [InlineData(null, PageAccessStatus.Unauthenticated)]
    [InlineData("reader", PageAccessStatus.Forbidden)]
    [InlineData("editor", PageAccessStatus.Allowed)]
    public async Task EvaluateRouteAsync_CombinesInheritedRoleAndPermissionWithTheRouteResource(
        string? role, PageAccessStatus expected)
    {
        using var services = CreateHost(role);
        var access = services.GetRequiredService<PageAccessEvaluator>();
        var ct = TestContext.Current.CancellationToken;

        var result = await access.EvaluateRouteAsync(Route(7), ct);
        Assert.Equal(expected, result.Status);
        Assert.NotEqual(PageAccessStatus.Allowed, (await access.EvaluateRouteAsync(Route(8), ct)).Status);
        Assert.NotEqual(PageAccessStatus.Allowed, (await access.EvaluateRouteAsync(typeof(EditorPage), ct)).Status);

        static RouteData Route(int id) => new(typeof(EditorPage), new Dictionary<string, object?> { ["id"] = id });
    }

    [Fact]
    public async Task EvaluateRouteAsync_UsesFreshIdentityAndHonorsFallbackAndAnonymousMetadata()
    {
        using var services = CreateHost(null);
        var caller = services.GetRequiredService<ICallerPrincipalResolver>();
        var access = services.GetRequiredService<PageAccessEvaluator>();
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(PageAccessStatus.Unauthenticated, (await access.EvaluateRouteAsync(typeof(TestPage), ct)).Status);
        Assert.Equal(PageAccessStatus.Allowed, (await access.EvaluateRouteAsync(typeof(PublicPage), ct)).Status);

        caller.GetPrincipalAsync(ct).Returns(ValueTask.FromResult(Principal("reader")));
        Assert.Equal(PageAccessStatus.Allowed, (await access.EvaluateRouteAsync(typeof(TestPage), ct)).Status);
        Assert.Equal(PageAccessStatus.Forbidden, (await access.EvaluateRouteAsync(typeof(RestrictedPage), ct)).Status);
        caller.GetPrincipalAsync(ct).Returns(ValueTask.FromResult(Principal("editor")));
        Assert.Equal(PageAccessStatus.Allowed, (await access.EvaluateRouteAsync(typeof(RestrictedPage), ct)).Status);
    }

    [Fact]
    public async Task EvaluateRouteAsync_DoesNotLetAnonymousMetadataCancelAnExplicitCatalogPermission()
    {
        using var services = CreateHost("editor", product: false);
        var access = services.GetRequiredService<PageAccessEvaluator>();
        var ct = TestContext.Current.CancellationToken;
        Assert.False(await access.IsAuthorizedAsync("/public", ct));
        Assert.Equal(PageAccessStatus.Forbidden, (await access.EvaluateRouteAsync(typeof(PublicPage), ct)).Status);
    }

    [Theory]
    [InlineData(typeof(UnknownPolicyPage))]
    [InlineData(typeof(HttpSchemePage))]
    public async Task EvaluateRouteAsync_FailsClosedForUnavailablePoliciesOrHttpSchemes(Type page)
    {
        using var services = CreateHost("editor");
        var access = services.GetRequiredService<PageAccessEvaluator>();
        var result = await access.EvaluateRouteAsync(page, TestContext.Current.CancellationToken);
        Assert.Equal(PageAccessStatus.Forbidden, result.Status);
    }

    private static ServiceProvider CreateHost(string? role, bool product = true)
    {
        var pages = new PageRegistry();
        if (product) pages.AddHostPageAssembly(typeof(TestPage).Assembly);
        else pages.RegisterPage<PublicPage>("/public", "Public", requiredPermission: "Catalog.Read");
        pages.Seal();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore(options =>
        {
            options.FallbackPolicy = options.DefaultPolicy;
            options.AddPolicy(PermissionPolicyNames.For("Document.View"), policy => policy.RequireAssertion(context =>
                context.Resource is RouteData route && route.RouteValues["id"] is 7));
        });
        var caller = Substitute.For<ICallerPrincipalResolver>();
        caller.GetPrincipalAsync(Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(Principal(role)));
        services.AddSingleton(caller);
        services.AddSingleton<IPageCatalog>(pages);
        services.AddSingleton(TestPagePermissions.Create(false));
        services.AddScoped<PageAccessEvaluator>();
        return services.BuildServiceProvider();
    }

    private static ClaimsPrincipal Principal(string? role) =>
        new(role is null ? new ClaimsIdentity() : new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "fixture"));

    private sealed class TestPage : ComponentBase;

    [Authorize(Roles = "editor")]
    private class EditorBase : ComponentBase;

    [RequirePermission("Document.View")]
    private sealed class EditorPage : EditorBase;

    [AllowAnonymous]
    private sealed class PublicPage : EditorBase;

    [Authorize(Policy = "missing")]
    private sealed class UnknownPolicyPage : ComponentBase;

    [Authorize(AuthenticationSchemes = "secondary")]
    private sealed class HttpSchemePage : ComponentBase;

    [EditorRequirement]
    private sealed class RestrictedPage : ComponentBase;

    private sealed class EditorRequirementAttribute : Attribute, IAuthorizationRequirementData
    {
        public IEnumerable<IAuthorizationRequirement> GetRequirements() => [new RolesAuthorizationRequirement(["editor"])];
    }
}
