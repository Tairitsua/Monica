using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Core.Identity;
using Microsoft.AspNetCore.Components;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.UI.Pages;
using Monica.UI.Pages;
using Monica.UI.Authorization;
using Monica.UI.Routing;
using Monica.UI.Shell.Support;
using NSubstitute;
using Xunit;

namespace Test.Monica.UI.Shell.Support;

public sealed class PageAccessEvaluatorTests
{
    [Theory]
    [InlineData(PermissionFailureKind.Unauthenticated, "Unconfigured", PageAccessStatus.Unauthenticated, true)]
    [InlineData(PermissionFailureKind.Forbidden, "Denied", PageAccessStatus.Forbidden, false)]
    public async Task EvaluatePageAsync_WhenDenied_ShouldDistinguishLoginAndSetup(
        PermissionFailureKind kind, string reason, PageAccessStatus status, bool unconfigured)
    {
        var registry = TestPagePermissions.Registry(["Test.View"]);
        ConsoleCategories.Register(registry);
        registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Literal("Protected"),
            Navigation = [new(BuiltInNavigationCategoryIds.Module)],
            RequiredPermissions = ["Test.View"]
        });
        registry.Seal();
        var authorizer = Substitute.For<IPermissionAuthorizer>();
        authorizer.AuthorizeAsync("Test.View", null, Arg.Any<CancellationToken>())
            .Returns(new PermissionDecision(false, kind, reason));
        var evaluator = TestPagePermissions.Evaluator(registry, authorizer);
        var ct = TestContext.Current.CancellationToken;
        var access = await evaluator.EvaluatePageAsync(typeof(TestPage), ct);
        Assert.Equal(status, access.Status);
        Assert.Equal(unconfigured, access.IsUnconfigured);
        Assert.False(await evaluator.IsAuthorizedAsync<TestPage>(ct));
        Assert.False(await evaluator.IsRegisteredRouteAuthorizedAsync("/PROTECTED/", ct));
        Assert.False(await evaluator.IsAuthorizedAsync(registry.GetNavItems().Single(), ct));
    }

    [Fact]
    public async Task GetAuthorizedNavigationAsync_WhenAliasesShareAPage_ShouldCheckOncePerReadAndKeepCatalogOrder()
    {
        var registry = TestPagePermissions.Registry(["Test.View"]);
        ConsoleCategories.Register(registry);
        var category = BuiltInNavigationCategoryIds.Module;
        registry.AddPage<MultiEntryPage>(new()
        {
            Title = UIRegistryText.Literal("Reports"),
            RequiredPermissions = ["Test.View"],
            Navigation = [new(category, null, 3) { Route = "history" }, new(category, null, 1) { Route = "reports" }]
        });
        registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Literal("Settings"),
            RequiredPermissions = ["Test.View"],
            Navigation = [new(category, null, 2)]
        });
        registry.Seal();
        var allowed = false;
        var checks = 0;
        var evaluator = TestPagePermissions.Evaluator(registry, TestPagePermissions.Create((_, _) =>
        {
            checks++;
            return Task.FromResult(allowed);
        }));
        var ct = TestContext.Current.CancellationToken;

        Assert.Empty(await evaluator.GetAuthorizedNavigationAsync(ct));
        Assert.Equal(2, checks);
        allowed = true;
        var entries = await evaluator.GetAuthorizedNavigationAsync(ct);
        Assert.Equal(["reports", "protected", "history"], entries.Select(item => item.Route));
        Assert.Equal(4, checks);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            evaluator.GetAuthorizedNavigationAsync(new CancellationToken(true)));
    }

    [Fact]
    public async Task EvaluateRouteAsync_WhenMultipleAliasesExist_ShouldCheckEveryDistinctPermission()
    {
        var registry = TestPagePermissions.Registry(["Allowed", "Denied"]);
        ConsoleCategories.Register(registry);
        registry.AddPage<AliasPage>(new()
        {
            Title = UIRegistryText.Literal("Open"),
            Navigation = [new(BuiltInNavigationCategoryIds.Module)],
            RequiredPermissions = ["Allowed", "allowed", "Denied"]
        });
        registry.Seal();
        var calls = new List<string>();
        var evaluator = TestPagePermissions.Evaluator(registry, TestPagePermissions.Create((name, _) =>
        {
            calls.Add(name);
            return Task.FromResult(name == "Allowed");
        }));
        var ct = TestContext.Current.CancellationToken;
        var route = new RouteData(typeof(AliasPage), new Dictionary<string, object?>());
        Assert.Equal(PageAccessStatus.Forbidden, (await evaluator.EvaluateRouteAsync(route, ct)).Status);
        Assert.Equal(["Allowed", "Denied"], calls);
        calls.Clear();
        Assert.False(await evaluator.IsAuthorizedAsync(registry.GetNavItems().Single(), ct));
        Assert.Equal(["Allowed", "Denied"], calls);
        Assert.False(await evaluator.IsAuthorizedAsync<AliasPage>(ct));
        Assert.False(await evaluator.IsRegisteredRouteAuthorizedAsync("open/{id}", ct));
        Assert.False(await evaluator.IsRegisteredRouteAuthorizedAsync("open", ct));
    }

    [Fact]
    public async Task EvaluatePageAsync_WhenCheckFails_ShouldDenyAndPropagateCallerCancellation()
    {
        var registry = TestPagePermissions.Registry(["Test.View"]);
        ConsoleCategories.Register(registry);
        registry.AddPage<TestPage>(new() { Title = UIRegistryText.Literal("Protected"), RequiredPermissions = ["Test.View"] });
        registry.Seal();
        var evaluator = TestPagePermissions.Evaluator(registry, TestPagePermissions.Create((_, _) => throw new InvalidOperationException()));
        Assert.False(await evaluator.IsAuthorizedAsync<TestPage>(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<OperationCanceledException>(() => evaluator.EvaluatePageAsync(typeof(TestPage), new CancellationToken(true)));
    }

    [Fact]
    public async Task EvaluatePageAsync_WhenNotRegistered_ShouldAdmitOnlySystemAndSelectedProductPages()
    {
        var registry = TestPagePermissions.Registry();
        ConsoleCategories.Register(registry);
        registry.AddHostPageAssembly(typeof(TestPage).Assembly);
        registry.Seal();
        var evaluator = TestPagePermissions.Evaluator(registry, TestPagePermissions.Create(false));
        var ct = TestContext.Current.CancellationToken;
        foreach (var page in new[] { typeof(TestPage), typeof(ErrorPage), typeof(NotFoundPage) })
            Assert.Equal(PageAccessStatus.Allowed, (await evaluator.EvaluatePageAsync(page, ct)).Status);
        Assert.Equal(PageAccessStatus.NotFound, (await evaluator.EvaluatePageAsync(typeof(UISystemInfoPage), ct)).Status);
    }

    [Theory]
    [InlineData(null, PageAccessStatus.Unauthenticated)]
    [InlineData("reader", PageAccessStatus.Forbidden)]
    [InlineData("editor", PageAccessStatus.Allowed)]
    public async Task EvaluateRouteAsync_CombinesInheritedRoleAndPermissionWithTheRouteResource(
        string? role, PageAccessStatus expected)
    {
        using var services = CreateHost(role);
        var access = services.GetRequiredService<IPageAccess>();
        var ct = TestContext.Current.CancellationToken;

        var result = await access.EvaluateRouteAsync(Route(7), ct);
        Assert.Equal(expected, result.Status);
        Assert.NotEqual(PageAccessStatus.Allowed, (await access.EvaluateRouteAsync(Route(8), ct)).Status);
        Assert.NotEqual(PageAccessStatus.Allowed, (await access.EvaluatePageAsync(typeof(EditorPage), ct)).Status);

        static RouteData Route(int id) => new(typeof(EditorPage), new Dictionary<string, object?> { ["id"] = id });
    }

    [Fact]
    public async Task EvaluatePageAsync_UsesFreshIdentityAndHonorsFallbackAndAnonymousMetadata()
    {
        using var services = CreateHost(null);
        var caller = services.GetRequiredService<ICallerPrincipalResolver>();
        var access = services.GetRequiredService<IPageAccess>();
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(PageAccessStatus.Unauthenticated, (await access.EvaluatePageAsync(typeof(TestPage), ct)).Status);
        Assert.Equal(PageAccessStatus.Allowed, (await access.EvaluatePageAsync(typeof(PublicPage), ct)).Status);

        caller.GetPrincipalAsync(ct).Returns(ValueTask.FromResult(Principal("reader")));
        Assert.Equal(PageAccessStatus.Allowed, (await access.EvaluatePageAsync(typeof(TestPage), ct)).Status);
        Assert.Equal(PageAccessStatus.Forbidden, (await access.EvaluatePageAsync(typeof(RestrictedPage), ct)).Status);
        caller.GetPrincipalAsync(ct).Returns(ValueTask.FromResult(Principal("editor")));
        Assert.Equal(PageAccessStatus.Allowed, (await access.EvaluatePageAsync(typeof(RestrictedPage), ct)).Status);
    }

    [Fact]
    public async Task EvaluatePageAsync_DoesNotLetAnonymousMetadataCancelAnExplicitCatalogPermission()
    {
        using var services = CreateHost("editor", product: false);
        var access = services.GetRequiredService<IPageAccess>();
        var ct = TestContext.Current.CancellationToken;
        Assert.False(await access.IsAuthorizedAsync<PublicPage>(ct));
        Assert.Equal(PageAccessStatus.Forbidden, (await access.EvaluatePageAsync(typeof(PublicPage), ct)).Status);
    }

    [Theory]
    [InlineData(typeof(UnknownPolicyPage))]
    [InlineData(typeof(HttpSchemePage))]
    public async Task EvaluatePageAsync_FailsClosedForUnavailablePoliciesOrHttpSchemes(Type page)
    {
        using var services = CreateHost("editor");
        var access = services.GetRequiredService<IPageAccess>();
        var result = await access.EvaluatePageAsync(page, TestContext.Current.CancellationToken);
        Assert.Equal(PageAccessStatus.Forbidden, result.Status);
    }

    [Fact]
    public async Task IsRegisteredRouteAuthorizedAsync_WhenTemplateHasParameters_ShouldRequireExactRegisteredTemplate()
    {
        var registry = TestPagePermissions.Registry();
        registry.AddPage<AliasPage>(new() { Title = UIRegistryText.Literal("Aliases") });
        registry.Seal();
        var access = TestPagePermissions.Evaluator(registry, TestPagePermissions.Create());
        var ct = TestContext.Current.CancellationToken;

        Assert.True(await access.IsAuthorizedAsync<AliasPage>(ct));
        Assert.True(await access.IsRegisteredRouteAuthorizedAsync("/OPEN/{ID}/", ct));
        Assert.False(await access.IsRegisteredRouteAuthorizedAsync("/open/42", ct));
        Assert.False(await access.IsRegisteredRouteAuthorizedAsync("/missing", ct));
        Assert.False(await access.IsAuthorizedAsync<TestPage>(ct));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            access.IsRegisteredRouteAuthorizedAsync("/missing", new CancellationToken(true)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EvaluateRouteAsync_FailingProvidersLogOnlyStaticMetadataAndDeny(bool permissionFailure)
    {
        const string sensitive = "private-route-value";
        var logger = new AccessLogger();
        var failure = new InvalidOperationException(sensitive);
        using var services = CreateHost("editor", product: !permissionFailure, configure: collection =>
        {
            collection.AddSingleton<ILogger<PageAccessEvaluator>>(logger);
            if (permissionFailure)
            {
                collection.AddSingleton(TestPagePermissions.Create((_, _) => throw failure));
                return;
            }

            var handler = Substitute.For<IAuthorizationService>();
            handler.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(),
                    Arg.Any<IEnumerable<IAuthorizationRequirement>>())
                .Returns(Task.FromException<AuthorizationResult>(failure));
            collection.AddSingleton(handler);
        });

        var page = permissionFailure ? typeof(PublicPage) : typeof(TestPage);
        var route = new RouteData(page, new Dictionary<string, object?> { ["id"] = sensitive });
        var result = await services.GetRequiredService<IPageAccess>()
            .EvaluateRouteAsync(route, TestContext.Current.CancellationToken);

        Assert.Equal(new PageAccessResult(PageAccessStatus.Forbidden), result);
        var entry = Assert.Single(logger.Warnings);
        Assert.Null(entry.Exception);
        Assert.Contains(page.Name, entry.Message);
        Assert.Contains(nameof(InvalidOperationException), entry.Message);
        Assert.DoesNotContain(sensitive, entry.Message);
        if (permissionFailure) Assert.Contains("Catalog.Read", entry.Message);
    }

    [Fact]
    public async Task EvaluatePageAsync_AfterCancellationNeverPublishesALateGrant()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var services = CreateHost("editor", product: false, configure: collection =>
            collection.AddSingleton(TestPagePermissions.Create((_, _) =>
            {
                cancellation.Cancel();
                return Task.FromResult(true);
            })));

        var access = services.GetRequiredService<IPageAccess>();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            access.EvaluatePageAsync(typeof(PublicPage), cancellation.Token));
    }

    private sealed class AccessLogger : ILogger<PageAccessEvaluator>
    {
        public List<(string Message, Exception? Exception)> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add((formatter(state, exception), exception));
        }
    }

    private static ServiceProvider CreateHost(string? role, bool product = true, Action<IServiceCollection>? configure = null)
    {
        var pages = TestPagePermissions.Registry(["Catalog.Read"]);
        if (product) pages.AddHostPageAssembly(typeof(TestPage).Assembly);
        else pages.AddPage<PublicPage>(new() { Title = UIRegistryText.Literal("Public"), RequiredPermissions = ["Catalog.Read"] });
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
        services.AddScoped<IPageAccess, PageAccessEvaluator>();
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static ClaimsPrincipal Principal(string? role) =>
        new(role is null ? new ClaimsIdentity() : new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "fixture"));

    [Route("/protected")]
    private sealed class TestPage : ComponentBase;

    [Route("/reports")]
    [Route("/history")]
    private sealed class MultiEntryPage : ComponentBase;

    [Route("/open")]
    [Route("/open/{id}")]
    private sealed class AliasPage : ComponentBase;

    [Authorize(Roles = "editor")]
    private class EditorBase : ComponentBase;

    [RequirePermission("Document.View")]
    private sealed class EditorPage : EditorBase;

    [Route("/public")]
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
