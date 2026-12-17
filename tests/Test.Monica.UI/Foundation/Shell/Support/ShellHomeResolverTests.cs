using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.Core.UI.Pages;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.Shell.Support;

public sealed class ShellHomeResolverTests
{
    [Fact]
    public async Task ResolveHomeHrefAsync_ShouldSkipDeniedAndParameterizedRoutesAndPreferLowerPriority()
    {
        var registry = new PageRegistry();
        ConsoleCategories.Register(registry);
        registry.RegisterPage<OtherPage>("/late", "Late", homePriority: 20);
        registry.RegisterPage<DeniedPage>("/denied", "Denied", requiredPermission: "Denied", homePriority: -2);
        registry.RegisterPage<OtherPage>("/item/{id}", "Detail", homePriority: -1);
        registry.RegisterPage<FirstPage>("/first", "First", homePriority: 10);
        registry.Seal();
        using var provider = Services();
        var resolver = Resolve(registry, provider, new(), Root());

        Assert.Equal("/first", await resolver.ResolveHomeHrefAsync(TestContext.Current.CancellationToken));
        Assert.Equal("/late", await resolver.ResolveHrefAsync("/first", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ResolveHomeHrefAsync_WhenHomeConfigured_ShouldNormalizeAndPreferIt()
    {
        var registry = Registry(systemInfo: true);
        using var provider = Services();
        var resolver = Resolve(registry, provider, new ModuleShellUIOption { HomeRoute = " /custom/ " }, Root());
        Assert.Equal("/custom", await resolver.ResolveHomeHrefAsync(TestContext.Current.CancellationToken));
        Assert.Equal("/system-info", await resolver.ResolveHrefAsync("/CUSTOM", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ResolveHrefAsync_WhenSystemInfoAllowed_ShouldPreferItOverRootAndNav()
    {
        using var provider = Services();
        var resolver = Resolve(Registry(systemInfo: true), provider, new(), Root());
        Assert.Equal("/system-info", await resolver.ResolveHrefAsync("/other", TestContext.Current.CancellationToken));
        Assert.Equal("/", await resolver.ResolveHrefAsync("/system-info", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ResolveHomeHrefAsync_WhenRootRedirectsToSystemInfo_ShouldKeepSystemInfoAsHome()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = Services();
        var root = Root(new ShellRouteRedirect("/system-info"));
        var resolver = Resolve(Registry(systemInfo: true), provider, new(), root);

        Assert.Equal("/system-info", await resolver.ResolveHomeHrefAsync(ct));
        Assert.Equal("/first", await resolver.ResolveHrefAsync("/system-info", ct));
    }

    [Fact]
    public async Task ResolveHrefAsync_WhenSystemInfoDeniedAndRootActive_ShouldReturnRoot()
    {
        using var provider = Services();
        var resolver = Resolve(Registry(systemInfo: true, protect: true), provider, new(), Root());
        Assert.Equal("/", await resolver.ResolveHomeHrefAsync(TestContext.Current.CancellationToken));
        Assert.Equal("/", await resolver.ResolveHrefAsync("/other", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ResolveHrefAsync_WhenRootLoopsOrIsSuppressed_ShouldUseFirstAuthorizedHierarchyItem()
    {
        using var provider = Services();
        var registry = Registry(systemInfo: false);
        var looping = Resolve(registry, provider, new(), Root(new ShellRouteRedirect("/other")));
        Assert.Equal("/first", await looping.ResolveHrefAsync("/other", TestContext.Current.CancellationToken));
        var suppressed = Resolve(registry, provider, new(), Root(new SuppressMatchingMetadata()));
        Assert.Null(await suppressed.ResolveHomeHrefAsync(TestContext.Current.CancellationToken));
        Assert.Equal("/first", await suppressed.ResolveHrefAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ResolveHrefAsync_WhenOnlyCurrentComponentHasAliases_ShouldReturnNull()
    {
        var registry = new PageRegistry();
        ConsoleCategories.Register(registry);
        registry.RegisterPage<OtherPage>("/swagger", "Swagger", categoryId: BuiltInNavigationCategoryIds.Documentation, addToNav: true);
        registry.RegisterPage<OtherPage>("/swagger/{DocumentName}", "Swagger");
        registry.Seal();
        using var provider = Services();
        var resolver = Resolve(registry, provider, new(), Root(new ShellRouteRedirect("/swagger")));
        Assert.Null(await resolver.ResolveHrefAsync("/swagger/operations", TestContext.Current.CancellationToken));
    }

    private static PageRegistry Registry(bool systemInfo, bool protect = false)
    {
        var registry = new PageRegistry();
        ConsoleCategories.Register(registry);
        if (systemInfo) registry.RegisterPage<UISystemInfoPage>("/system-info", "System",
            requiredPermission: protect ? "Denied" : null, homePriority: 0);
        registry.RegisterPage<OtherPage>("/other", "Other", categoryId: BuiltInNavigationCategoryIds.Documentation, addToNav: true);
        registry.RegisterPage<DeniedPage>("/denied", "Denied", categoryId: BuiltInNavigationCategoryIds.AI, addToNav: true, requiredPermission: "Denied");
        registry.RegisterPage<FirstPage>("/first", "First", categoryId: BuiltInNavigationCategoryIds.Module, addToNav: true, navOrder: 500);
        registry.Seal();
        return registry;
    }

    private static ServiceProvider Services() => new ServiceCollection().AddSingleton(TestPagePermissions.Create(false)).BuildServiceProvider();

    private static ShellHomeResolver Resolve(PageRegistry registry, IServiceProvider provider, ModuleShellUIOption options, params EndpointDataSource[] endpoints) =>
        new(Options.Create(options), registry, TestPagePermissions.Evaluator(registry, provider.GetRequiredService<global::Monica.Core.Authorization.IPermissionAuthorizer>()), endpoints);

    private static EndpointDataSource Root(params object[] metadata) => new DefaultEndpointDataSource(
        new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/"), 0, new EndpointMetadataCollection(metadata), "root"));

    private sealed class FirstPage : ComponentBase;
    private sealed class OtherPage : ComponentBase;
    private sealed class DeniedPage : ComponentBase;
}
