using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.Core.UI.Pages;
using Monica.UI.Pages;
using Monica.UI.Shell.Components;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Test.Monica.UI.Shell.Components.Support;
using Xunit;

namespace Test.Monica.UI.Hosting;

public sealed class ModuleUIHostRouteAdmissionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpRoutes_WhenModulePageIsRegistered_ShouldAdmitOnlyRegisteredComponent(bool addToNav)
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new Factory(addToNav: addToNav).CreateAsync(cancellationToken: token);
        using var client = CreateClient(application);
        var tracker = application.Services.GetRequiredService<RouteInstantiationTracker>();

        using var registered = await client.GetAsync(RegisteredTestPage.ROUTE, token);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        Assert.Contains(RegisteredTestPage.MARKER, await registered.Content.ReadAsStringAsync(token));

        // Admission is by component type, including additional route aliases and parameters.
        using var alias = await client.GetAsync("/route-admission/alias/deep-link", token);
        Assert.Equal(HttpStatusCode.OK, alias.StatusCode);
        Assert.Contains($"{RegisteredTestPage.MARKER}:deep-link", await alias.Content.ReadAsStringAsync(token));
        Assert.Equal(2, tracker.RegisteredPageInitializations);

        using var unregistered = await client.GetAsync(UnregisteredTestPage.ROUTE, token);
        Assert.Equal(HttpStatusCode.NotFound, unregistered.StatusCode);
        Assert.DoesNotContain(UnregisteredTestPage.MARKER, await unregistered.Content.ReadAsStringAsync(token));
        Assert.Equal(0, tracker.UnregisteredPageInitializations);

        AssertComponentEndpoints<RegisteredTestPage>(application, suppressed: false);
        AssertComponentEndpoints<UnregisteredTestPage>(application, suppressed: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpRoutes_WhenCoreWorkbenchesAreNotRegistered_ShouldOmitTheirAssemblyButKeepSystemPages(bool customRoot)
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new Factory(customRoot: customRoot).CreateAsync(cancellationToken: token);
        using var client = CreateClient(application);

        using var error = await client.GetAsync(ErrorPage.PAGE_URL, token);
        Assert.Equal(HttpStatusCode.OK, error.StatusCode);
        Assert.Contains("error-page-title", await error.Content.ReadAsStringAsync(token));

        using var notFound = await client.GetAsync(NotFoundPage.PAGE_URL, token);
        Assert.Equal(HttpStatusCode.OK, notFound.StatusCode);
        Assert.Contains("not-found-page-title", await notFound.Content.ReadAsStringAsync(token));

        using var missing = new HttpRequestMessage(HttpMethod.Get, UISystemInfoPage.PAGE_URL);
        missing.Headers.Add("Accept", "text/html");
        using var disabled = await client.SendAsync(missing, token);
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        Assert.Contains("not-found-page-title", await disabled.Content.ReadAsStringAsync(token));
        AssertComponentEndpoints<ErrorPage>(application, suppressed: false);
        AssertComponentEndpoints<NotFoundPage>(application, suppressed: false);
        Assert.DoesNotContain(typeof(UISystemInfoPage).Assembly,
            application.Services.GetRequiredService<IPageCatalog>().GetAdditionalAssemblies());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpRoutes_WhenAssemblyIsSelectedForHostProduct_ShouldAdmitUnregisteredPage(bool customRoot)
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new Factory(customRoot: customRoot, addProductAssembly: true)
            .CreateAsync(cancellationToken: token);
        using var client = CreateClient(application);

        Assert.Empty(application.Services.GetRequiredService<IPageCatalog>().GetRegisteredPages());
        using var response = await client.GetAsync(UnregisteredTestPage.ROUTE, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(UnregisteredTestPage.MARKER, await response.Content.ReadAsStringAsync(token));
        Assert.Equal(1, application.Services.GetRequiredService<RouteInstantiationTracker>().UnregisteredPageInitializations);
        AssertComponentEndpoints<UnregisteredTestPage>(application, suppressed: false);
    }

    private static HttpClient CreateClient(MonicaTestApplication application) =>
        ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

    private static void AssertComponentEndpoints<TPage>(MonicaTestApplication application, bool suppressed)
    {
        var endpoints = application.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type == typeof(TPage))
            .ToArray();

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, endpoint => Assert.Equal(suppressed,
            endpoint.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching == true));
    }

    private sealed class Factory(bool customRoot = false, bool? addToNav = null, bool addProductAssembly = false)
        : MonicaTestApplicationFactory<ModuleUIHostRouteAdmissionTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.UI");

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            builder.Environment.ApplicationName = typeof(ModuleUIHostRouteAdmissionTests).Assembly.GetName().Name!;
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            if (customRoot)
            {
                builder.AddUIHost<TestDocumentRoot>();
            }
            else
            {
                builder.AddUIHost(options =>
                {
                    if (addProductAssembly)
                    {
                        options.AddPageAssembly(typeof(UnregisteredTestPage).Assembly);
                    }
                });
            }

            if (addToNav is { } showInNavigation)
            {
                builder.AddUIConsole(options => options.ConfigureNavigation(registry =>
                    registry.AddPage<RegisteredTestPage>(new()
                    {
                        Title = UIRegistryText.Literal("Registered page"),
                        Navigation = showInNavigation ? [new(BuiltInNavigationCategoryIds.Uncategorized)] : []
                    })));
            }
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddSingleton<RouteInstantiationTracker>();
        }
    }

    public sealed class TestDocumentRoot : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<AppRouter>(0);
            builder.CloseComponent();
        }
    }
}
