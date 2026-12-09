using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.WebApi.UI.UISwagger.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.UI.Theming;
using Monica.WebApi.Swagger.Models;
using Test.Monica.UI.WebApi.Swagger.Support;
using Xunit;

namespace Test.Monica.UI.WebApi.Swagger.Composition;

public sealed class SwaggerUiCompositionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_WhenRegisteredDirectlyOrTransitivelyWithoutShell_ShouldProvideStandaloneBootstrap(bool transitive)
    {
        var factory = new SwaggerUiTestApplicationFactory(transitive: transitive);
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        var html = await client.GetStringAsync("/swagger/index.html", TestContext.Current.CancellationToken);
        using var configuration = SwaggerUiIndexRendererTests.ReadConfiguration(html);

        application.Application.Modules.IsRegistered(typeof(ModuleShellUI)).Should().BeFalse();
        application.Application.Modules.IsRegistered(typeof(ModuleLocalization)).Should().BeTrue();
        configuration.RootElement.GetProperty("buttons").GetArrayLength().Should().Be(0);
        configuration.RootElement.GetProperty("defaults").GetProperty("themeKind").GetInt32().Should().Be(0);
        configuration.RootElement.GetProperty("defaults").GetProperty("isDarkMode").GetBoolean().Should().BeFalse();
        html.Should().Contain("/_content/Monica.WebApi.UI/UISwagger/custom.js");
    }

    [Fact]
    public async Task Create_WhenShellIsComposed_ShouldUseItsDefaultsAndEnabledOrderedNavigation()
    {
        var factory = new SwaggerUiTestApplicationFactory(
            includeShell: true,
            configureUi: options => options.NavigationButtons.AddRange(
            [
                new SwaggerNavigationButton { Name = "Second", Path = "second", Order = 10 },
                new SwaggerNavigationButton { Name = "Hidden", Path = "hidden", Enabled = false, Order = -1 },
                new SwaggerNavigationButton { Name = "First", Path = "~/first", Order = 0 }
            ]));
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        var html = await client.GetStringAsync("/swagger/index.html", TestContext.Current.CancellationToken);
        using var configuration = SwaggerUiIndexRendererTests.ReadConfiguration(html);

        configuration.RootElement.GetProperty("defaults").GetProperty("themeKind").GetInt32()
            .Should().Be((int)MonicaThemeKind.Grove);
        configuration.RootElement.GetProperty("defaults").GetProperty("isDarkMode").GetBoolean().Should().BeTrue();
        configuration.RootElement.GetProperty("buttons").EnumerateArray()
            .Select(static button => button.GetProperty("name").GetString()).Should().Equal("First", "Second");
    }

    [Fact]
    public async Task Render_WhenCultureCookieChanges_ShouldResolveActualResourceLabelsPerRequestAndVaryHtmlCache()
    {
        var factory = new SwaggerUiTestApplicationFactory();
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);
        using var chineseResponse = await client.GetAsync("/swagger/index.html", TestContext.Current.CancellationToken);
        using var chinese = SwaggerUiIndexRendererTests.ReadConfiguration(
            await chineseResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/swagger/index.html");
        request.Headers.Add("Cookie", ".AspNetCore.Culture=c=en-US|uic=en-US");
        using var englishResponse = await client.SendAsync(request, TestContext.Current.CancellationToken);
        using var english = SwaggerUiIndexRendererTests.ReadConfiguration(
            await englishResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        chineseResponse.EnsureSuccessStatusCode();
        englishResponse.EnsureSuccessStatusCode();
        chinese.RootElement.GetProperty("culture").GetString().Should().Be("zh-CN");
        english.RootElement.GetProperty("culture").GetString().Should().Be("en-US");
        chinese.RootElement.GetProperty("labels").GetProperty("close").GetString().Should().Be("关闭");
        english.RootElement.GetProperty("labels").GetProperty("close").GetString().Should().Be("Close");
        englishResponse.Headers.Vary.Should().Contain("Cookie");
        factory.EffectiveOptions!.HeadContent.Should().Be("<meta name=host-content />");
    }

    [Theory]
    [InlineData("swagger", "../swagger/v1/swagger.json")]
    [InlineData("reference/api", "../../swagger/v1/swagger.json")]
    [InlineData("", "./swagger/v1/swagger.json")]
    public async Task Configure_WhenHostChangesFinalUiPrefixAndMountsApplication_ShouldResolveTheRealDocumentRoute(
        string finalPrefix,
        string expectedDocumentUrl)
    {
        var factory = new SwaggerUiTestApplicationFactory(finalPrefix: finalPrefix, mounted: true);
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);
        var indexPath = $"/review-mount/{(finalPrefix.Length == 0 ? "" : finalPrefix + "/")}index.html";

        var html = await client.GetStringAsync(indexPath, TestContext.Current.CancellationToken);
        using var configuration = SwaggerUiIndexRendererTests.ReadConfiguration(html);
        var document = factory.EffectiveOptions!.Endpoints.First();
        var documentUri = new Uri(new Uri(client.BaseAddress!, indexPath), document.Url);
        using var response = await client.GetAsync(documentUri, TestContext.Current.CancellationToken);

        document.Url.Should().Be(expectedDocumentUrl);
        documentUri.AbsolutePath.Should().Be("/review-mount/swagger/v1/swagger.json");
        response.EnsureSuccessStatusCode();
        using var spec = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        spec.RootElement.GetProperty("openapi").GetString().Should().StartWith("3.0");
        spec.RootElement.GetProperty("servers")[0].GetProperty("url").GetString().Should().EndWith("/review-mount");
        using var asset = await client.GetAsync(indexPath.Replace("index.html", "monica-openapi.js"),
            TestContext.Current.CancellationToken);
        asset.EnsureSuccessStatusCode();
        using var headRequest = new HttpRequestMessage(HttpMethod.Head, indexPath);
        using var headResponse = await client.SendAsync(headRequest, TestContext.Current.CancellationToken);
        headResponse.EnsureSuccessStatusCode();
        (await headResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        if (finalPrefix.Length != 0)
        {
            using var redirect = await client.GetAsync($"/review-mount/{finalPrefix}?doc=monica", TestContext.Current.CancellationToken);
            redirect.StatusCode.Should().Be(System.Net.HttpStatusCode.Found);
            redirect.Headers.Location!.OriginalString.Should().Be($"{finalPrefix.Split('/')[^1]}/index.html?doc=monica");
        }
        html.Should().Contain("/review-mount/_content/Monica.WebApi.UI/UISwagger/custom.js");
        configuration.RootElement.GetProperty("storage").GetProperty("moduleUrl").GetString()
            .Should().Be("/review-mount/_content/Monica.UI/js/mo-browser-storage.js");
    }

    [Fact]
    public async Task Configure_WhenHostSuppliesIndexAndRequestOptions_ShouldPreserveThemAndExternalDocumentUrl()
    {
        var factoryCalls = 0;
        CountingStream? original = null;
        const string external = "https://consumer.example.test/openapi.json";
        const string unsafeLabel = "</script><script>literal</script> %(DocumentTitle)";
        var factory = new SwaggerUiTestApplicationFactory(hostSetup: options =>
        {
            options.IndexStream = () =>
            {
                factoryCalls++;
                return original = new CountingStream(
                    "<html><head>%(HeadContent)</head><body>host-index:%(DocumentTitle)<script id=\"mo-openapi-config\" type=\"application/json\">%(ConfigObject)</script></body></html>");
            };
            options.Endpoints.First().Url = external;
            options.Endpoints.First().Name = unsafeLabel;
            options.CacheLifetime = TimeSpan.FromMinutes(3);
            options.PersistAuthorization = true;
        });
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        using var response = await client.GetAsync("/swagger/index.html", TestContext.Current.CancellationToken);
        var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var configuration = SwaggerUiIndexRendererTests.ReadConfiguration(html);

        response.EnsureSuccessStatusCode();
        factoryCalls.Should().Be(1);
        original!.DisposalCount.Should().Be(1);
        configuration.RootElement.GetProperty("buttons").GetArrayLength().Should().Be(0);
        html.Should().Contain("host-index:").And.Contain("<meta name=host-content />");
        factory.EffectiveOptions!.Endpoints.First().Url.Should().Be(external);
        html.Should().NotContain(unsafeLabel).And.Contain("\\u0025(DocumentTitle)");
        var marker = "<script id=\"mo-openapi-config\" type=\"application/json\">";
        var start = html.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        using var nativeConfig = JsonDocument.Parse(html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)]);
        nativeConfig.RootElement.GetProperty("urls")[0].GetProperty("name").GetString().Should().Be(unsafeLabel);
        nativeConfig.RootElement.GetProperty("persistAuthorization").GetBoolean().Should().BeTrue();
        response.Headers.CacheControl!.MaxAge.Should().Be(TimeSpan.FromMinutes(3));
    }

    [Fact]
    public async Task Create_WhenOnlyNativeSwaggerIsRegistered_ShouldKeepLocalizationAndShellOptional()
    {
        var factory = new SwaggerUiTestApplicationFactory(enhance: false);
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        var html = await client.GetStringAsync("/swagger/index.html", TestContext.Current.CancellationToken);

        application.Application.Modules.IsRegistered(typeof(ModuleLocalization)).Should().BeFalse();
        application.Application.Modules.IsRegistered(typeof(ModuleShellUI)).Should().BeFalse();
        html.Should().NotContain("id=\"mo-swagger-config\"");
        html.Should().Contain("monica-openapi.js").And.Contain("monica-openapi.css");
        using var script = await client.GetAsync("/swagger/monica-openapi.js", TestContext.Current.CancellationToken);
        using var style = await client.GetAsync("/swagger/monica-openapi.css", TestContext.Current.CancellationToken);
        script.EnsureSuccessStatusCode();
        style.EnsureSuccessStatusCode();
    }

    private static HttpClient CreateClient(MonicaTestApplication application) =>
        application.Services.GetRequiredService<IServer>().Should().BeOfType<TestServer>().Which.CreateClient();

    private sealed class CountingStream(string template) : MemoryStream(Encoding.UTF8.GetBytes(template))
    {
        internal int DisposalCount { get; private set; }
        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposalCount++;
            base.Dispose(disposing);
        }
    }

    private sealed class SwaggerUiTestApplicationFactory(
        bool transitive = false,
        bool includeShell = false,
        string finalPrefix = "swagger",
        bool mounted = false,
        bool enhance = true,
        Action<ModuleSwaggerUIOption>? configureUi = null,
        Action<SwaggerUiOptions>? hostSetup = null)
        : MonicaTestApplicationFactory<ModuleSwaggerUI>
    {
        internal SwaggerUiOptions? EffectiveOptions { get; private set; }

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            builder.Environment.ApplicationName = typeof(ModuleSwaggerUI).Assembly.GetName().Name!;
            builder.Services.AddEndpointsApiExplorer();
            if (mounted)
            {
                builder.Services.AddSingleton<IStartupFilter>(new MountedApplicationStartupFilter());
            }
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureModuleSystem(static options => options.AutoAddMonicaHttpListener = false);
            builder.AddSwagger(options =>
            {
                options.DisableXmlDocumentation = true;
                options.RoutePrefix = "initial-prefix";
                options.ExtendSwaggerUIAction = ui =>
                {
                    ui.RoutePrefix = finalPrefix;
                    ui.HeadContent = "<meta name=host-content />";
                    hostSetup?.Invoke(ui);
                    EffectiveOptions = ui;
                };
            });

            if (!enhance)
            {
                return;
            }

            if (transitive)
            {
                builder.AddModule<SwaggerUiConsumerModule, SwaggerUiConsumerModuleOption>();
            }
            else
            {
                builder.AddSwaggerUI(configureUi);
            }

            // Registration order deliberately places localization after Swagger's registration.
            // The production optional ordering edge must place its middleware before native Swagger.
            builder.AddLocalization(static options => options.DefaultCulture = "zh-CN");
            if (includeShell)
            {
                builder.AddUIShell();
                builder.AddUI(static options =>
                {
                    options.DefaultTheme = MonicaThemeKind.Grove;
                    options.DefaultDarkMode = true;
                });
            }
        }
    }

    private sealed class MountedApplicationStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.UsePathBase("/review-mount");
            next(app);
        };
    }
}

public sealed class SwaggerUiConsumerModule : MonicaModule<SwaggerUiConsumerModuleOption>
{
    public override void Describe(ModuleDescriptor module) => module.Require<ModuleSwaggerUI>();
}

public sealed class SwaggerUiConsumerModuleOption : ModuleOptions<SwaggerUiConsumerModule>;
