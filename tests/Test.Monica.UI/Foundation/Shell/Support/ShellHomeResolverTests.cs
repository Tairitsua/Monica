using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.Core.UI.Pages;
using Monica.UI.Hosting;
using Monica.UI.Routing;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.Shell.Support;

public sealed class ShellHomeResolverTests
{
    [Fact]
    public async Task ResolveHomeHrefAsync_ShouldPreferTheHighestPriorityAllowedConcreteDestination()
    {
        var registry = TestPagePermissions.Registry(["Denied"]);
        ConsoleCategories.Register(registry);
        registry.AddPage<LatePage>(new() { Title = UIRegistryText.Literal("Late"), HomePriority = 20 });
        registry.AddPage<DeniedPage>(new()
        {
            Title = UIRegistryText.Literal("Denied"),
            RequiredPermissions = ["Denied"],
            HomePriority = -2
        });
        registry.AddPage<DetailPage>(new() { Title = UIRegistryText.Literal("Detail") });
        registry.AddPage<FirstPage>(new() { Title = UIRegistryText.Literal("First"), HomePriority = 10 });
        registry.Seal();
        Assert.True(registry.TryGetRegisteredPage(typeof(DetailPage), out var detail));
        Assert.Null(detail.Href);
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
        var root = Root(new RouteRedirect("/system-info"));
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
        var looping = Resolve(registry, provider, new(), Root(new RouteRedirect("/other")));
        Assert.Equal("/first", await looping.ResolveHrefAsync("/other", TestContext.Current.CancellationToken));
        var suppressed = Resolve(registry, provider, new(), Root(new SuppressMatchingMetadata()));
        Assert.Null(await suppressed.ResolveHomeHrefAsync(TestContext.Current.CancellationToken));
        Assert.Equal("/first", await suppressed.ResolveHrefAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ResolveHrefAsync_WhenOnlyCurrentComponentHasAliases_ShouldReturnNull()
    {
        var registry = TestPagePermissions.Registry();
        ConsoleCategories.Register(registry);
        registry.AddPage<SwaggerPage>(new()
        {
            Title = UIRegistryText.Literal("Swagger"),
            Navigation = [new(BuiltInNavigationCategoryIds.Documentation)]
        });
        registry.Seal();
        using var provider = Services();
        var resolver = Resolve(registry, provider, new(), Root(new RouteRedirect("/swagger")));
        Assert.Null(await resolver.ResolveHrefAsync("/swagger/operations", TestContext.Current.CancellationToken));
    }

    private static PageRegistry Registry(bool systemInfo, bool protect = false)
    {
        var registry = TestPagePermissions.Registry(["Denied"]);
        ConsoleCategories.Register(registry);
        if (systemInfo)
        {
            registry.AddPage<UISystemInfoPage>(new()
            {
                Title = UIRegistryText.Literal("System"),
                RequiredPermissions = protect ? ["Denied"] : [],
                HomePriority = 0
            });
        }
        registry.AddPage<OtherPage>(new()
        {
            Title = UIRegistryText.Literal("Other"),
            Navigation = [new(BuiltInNavigationCategoryIds.Documentation)]
        });
        registry.AddPage<DeniedPage>(new()
        {
            Title = UIRegistryText.Literal("Denied"),
            RequiredPermissions = ["Denied"],
            Navigation = [new(BuiltInNavigationCategoryIds.AI)]
        });
        registry.AddPage<FirstPage>(new()
        {
            Title = UIRegistryText.Literal("First"),
            Navigation = [new(BuiltInNavigationCategoryIds.Module, Order: 500)]
        });
        registry.Seal();
        return registry;
    }

    private static ServiceProvider Services() => new ServiceCollection().AddSingleton(TestPagePermissions.Create(false)).BuildServiceProvider();

    private static ShellHomeResolver Resolve(PageRegistry registry, IServiceProvider provider, ModuleShellUIOption options, params EndpointDataSource[] endpoints) =>
        new(Options.Create(options), registry, TestPagePermissions.Evaluator(registry, provider.GetRequiredService<global::Monica.Core.Authorization.IPermissionAuthorizer>()), endpoints);

    private static EndpointDataSource Root(params object[] metadata) => new DefaultEndpointDataSource(
        new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/"), 0, new EndpointMetadataCollection(metadata), "root"));

    [Route("/first")]
    private sealed class FirstPage : ComponentBase;

    [Route("/other")]
    private sealed class OtherPage : ComponentBase;

    [Route("/home/denied")]
    private sealed class DeniedPage : ComponentBase;

    [Route("/late")]
    private sealed class LatePage : ComponentBase;

    [Route("/item/{id}")]
    private sealed class DetailPage : ComponentBase;

    [Route("/swagger")]
    [Route("/swagger/{DocumentName}")]
    private sealed class SwaggerPage : ComponentBase;
}
