using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.DevOps.UI.K8S.Pages;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.UI.Authorization;
using Monica.UI.Routing;
using Xunit;

namespace Test.Monica.DevOps.K8S.Modules;

public sealed class ModuleK8SUITests
{
    [Fact]
    public async Task AddK8SUI_WhenRoutesAreComposed_ShouldPublishOneRoutedOwnerForAllThreeDestinations()
    {
        await using var application = await new K8SUIApplicationFactory().CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        var catalog = application.Services.GetRequiredService<IPageCatalog>();
        var page = Assert.Single(catalog.GetRegisteredPages(), definition => definition.ComponentType == typeof(K8SPage));
        Assert.Equal([K8SPermissions.View], page.RequiredPermissions);
        Assert.Equal(WorkbenchRoutes.Kubernetes, page.Href);

        foreach (var route in new[] { WorkbenchRoutes.Kubernetes, WorkbenchRoutes.KubernetesPods, WorkbenchRoutes.KubernetesConfig })
        {
            Assert.True(catalog.TryGetRegisteredPage(route, out var alias));
            Assert.Same(page, alias);

            var routedOwner = Assert.Single(typeof(K8SPage).Assembly.GetTypes(), type =>
                type.GetCustomAttributes<RouteAttribute>(inherit: false)
                    .Any(attribute => attribute.Template == route));
            Assert.Equal(page.ComponentType, routedOwner);
        }

        Assert.Empty(typeof(K8SRuntimeConfigPage).GetCustomAttributes<RouteAttribute>(inherit: false));
    }

    [Fact]
    public async Task AddK8SUI_WhenInventoryRequiresAuthentication_ShouldDenyAnonymousAccessToAllThreeDestinations()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var application = await new K8SUIApplicationFactory(requireAuthentication: true).CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);
        var catalog = scope.Resolve<IPageCatalog>();
        var evaluator = scope.Resolve<IPageAccess>();

        foreach (var route in new[] { WorkbenchRoutes.Kubernetes, WorkbenchRoutes.KubernetesPods, WorkbenchRoutes.KubernetesConfig })
        {
            Assert.True(catalog.TryGetRegisteredPage(route, out var page));
            Assert.Equal([K8SPermissions.View], page.RequiredPermissions);
            Assert.False(await evaluator.IsRegisteredRouteAuthorizedAsync(route, ct));
            Assert.Equal(PageAccessStatus.Unauthenticated, (await evaluator.EvaluateRouteAsync(
                new RouteData(page.ComponentType, new Dictionary<string, object?>()), ct)).Status);
        }
    }

    [Theory]
    [InlineData("https://localhost/", "https://localhost/k8s/config", true)]
    [InlineData("https://localhost/host/", "https://localhost/host/K8S/CONFIG/?ns=alpha&kind=deployment&q=api#editor", true)]
    [InlineData("https://localhost/host/", "https://localhost/host/k8s?ns=alpha#runtime-config", false)]
    [InlineData("https://localhost/host/", "https://localhost/host/k8s?q=runtime-config", false)]
    public void IsRuntimeConfigurationRoute_WhenHostPathAndReturnHintsVary_ShouldSelectOnlyTheConfigPath(
        string baseUri,
        string uri,
        bool expected)
    {
        Assert.Equal(expected, K8SPage.IsRuntimeConfigurationRoute(new TestNavigationManager(baseUri, uri)));
    }

    [Fact]
    public void IsRuntimeConfigurationRoute_WhenHistoryReturnsWithUnchangedHints_ShouldFollowEachDestination()
    {
        var navigation = new TestNavigationManager(
            "https://localhost/host/",
            "https://localhost/host/k8s?ns=alpha&kind=deployment&q=api");

        Assert.False(K8SPage.IsRuntimeConfigurationRoute(navigation));
        navigation.Adopt("k8s/config?ns=alpha&kind=deployment&q=api");
        Assert.True(K8SPage.IsRuntimeConfigurationRoute(navigation));
        navigation.Adopt("k8s?ns=alpha&kind=deployment&q=api");
        Assert.False(K8SPage.IsRuntimeConfigurationRoute(navigation));
        navigation.Adopt("k8s/config?ns=alpha&kind=deployment&q=api");
        Assert.True(K8SPage.IsRuntimeConfigurationRoute(navigation));
    }

    private sealed class K8SUIApplicationFactory(bool requireAuthentication = false)
        : MonicaTestApplicationFactory<ModuleK8SUITests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.DevOps");

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            // Compose the shell with the UI module's real static-asset manifest in TestServer.
            builder.Environment.ApplicationName = typeof(ModuleK8SUI).Assembly.GetName().Name!;
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddK8SUI();
            builder.AddAuthorization(auth =>
            {
                var inventory = auth.For(K8SPermissions.View);
                if (requireAuthentication) inventory.RequireAuthenticated();
                else inventory.AllowAnonymous();
            });
        }
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager(string baseUri, string uri) => Initialize(baseUri, uri);

        internal void Adopt(string uri) => Uri = ToAbsoluteUri(uri).AbsoluteUri;
    }
}
