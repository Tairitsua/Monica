using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Authorization.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.UI.Hosting;
using Monica.UI.Localization;
using Monica.UI.Pages;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.Shell.Support;

public sealed class PageDiagnosticsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ExplainPage_WhenModuleContributesAliases_ShouldProjectCompiledAccessAndEffectiveDestinations()
    {
        await using var app = await new Factory(ConfigureConsole).CreateAsync(cancellationToken: Token);
        var pages = app.Services.GetRequiredService<IPageCatalog>();
        var diagnostics = app.Services.GetRequiredService<PageDiagnostics>();
        Assert.True(pages.TryGetRegisteredPage("/EXPLAIN/REPORTS/{ID}/", out var page));
        var result = diagnostics.ExplainPage(page.ComponentType);

        Assert.Equal(nameof(ReportsPage), result.ComponentName);
        Assert.Equal(typeof(ReportsPage).FullName, result.ComponentFullName);
        Assert.Equal(typeof(ReportsPage).Assembly.GetName().Name, result.AssemblyName);
        Assert.Equal(ModuleKey.FromModuleType(typeof(ReportsModule)).Id, result.OwnerModuleId);
        Assert.Equal(PageAdmissionKind.RegisteredConsole, result.AdmissionKind);
        Assert.Equal(UISurface.Console, result.Surface);
        Assert.True(result.IsEnabled);
        Assert.Equal(["explain/reports", "explain/reports/charts", "explain/reports/{id}"], result.DeclaredRoutes);
        Assert.Equal("explain/reports", result.PrimaryRoute);
        Assert.Equal("reports", result.FocusScope);
        Assert.True(result.DefaultFocusMode);
        Assert.Equal(20, result.HomePriority);
        Assert.Equal([
            new PagePermissionExplanation("Reports.Read", PermissionRuleKind.Authenticated, PermissionResourceMode.Supported),
            new PagePermissionExplanation("Reports.Export", PermissionRuleKind.Unconfigured, PermissionResourceMode.None)
        ], result.RequiredPermissions);
        var resource = typeof(SharedResource).FullName;
        Assert.Equal([
            new PageNavigationDestination("explain/reports", "/explain/reports", "example.reports", 10, "table",
                "Reports:Title", resource, "Reports:Details", resource),
            new PageNavigationDestination("explain/reports/charts", "/explain/reports/charts", "example.reports", 20, null,
                "Charts", null, "Chart details", null)
        ], result.NavigationDestinations);

        var json = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("localized fallback", json);
        Assert.Equal(json, JsonSerializer.Serialize(diagnostics.ExplainPage(typeof(ReportsPage))));
        Assert.Equal(json, JsonSerializer.Serialize(JsonSerializer.Deserialize<PageExplanation>(json)));
        var host = diagnostics.ExplainPage(typeof(HostPage));
        Assert.Null(host.OwnerModuleId);
        Assert.Equal(PageAdmissionKind.RegisteredConsole, host.AdmissionKind);
        Assert.Equal("explain/host", host.PrimaryRoute);
        Assert.Empty(host.NavigationDestinations);
        Assert.Empty(host.RequiredPermissions);
        Assert.Equal(2, pages.GetRegisteredPages().Count);
    }

    [Fact]
    public async Task ExplainPage_WhenContributorIsDisabled_ShouldKeepRoutesWithoutInferringOwnershipFromEnabledPeers()
    {
        await using var app = await new Factory(builder =>
        {
            ConfigureConsole(builder);
            builder.AddModule<ReportsDependency, ReportsDependencyOptions>().Disable("Unavailable");
        }).CreateAsync(cancellationToken: Token);
        var diagnostics = app.Services.GetRequiredService<PageDiagnostics>();
        var result = diagnostics.ExplainPage(typeof(ReportsPage));

        Assert.Equal(PageAdmissionKind.Unregistered, result.AdmissionKind);
        Assert.False(result.IsEnabled);
        Assert.Null(result.OwnerModuleId);
        Assert.Null(result.Surface);
        Assert.Null(result.PrimaryRoute);
        Assert.Null(result.FocusScope);
        Assert.False(result.DefaultFocusMode);
        Assert.Null(result.HomePriority);
        Assert.Empty(result.NavigationDestinations);
        Assert.Empty(result.RequiredPermissions);
        Assert.Equal(["explain/reports", "explain/reports/charts", "explain/reports/{id}"], result.DeclaredRoutes);
        Assert.True(diagnostics.ExplainPage(typeof(HostPage)).IsEnabled);
        await using var scope = app.CreateScope(Token);
        var access = await scope.Resolve<PageAccessEvaluator>().EvaluatePageAsync(typeof(ReportsPage), Token);
        Assert.Equal(PageAccessStatus.NotFound, access.Status);
    }

    [Fact]
    public async Task ExplainPage_WhenOnlyUIHostIsInstalled_ShouldDistinguishProductSystemAndUnregisteredComponents()
    {
        await using var app = await new Factory(builder =>
            builder.AddUIHost(options => options.AddPageAssembly(typeof(HostPage).Assembly))).CreateAsync(cancellationToken: Token);
        var diagnostics = app.Services.GetRequiredService<PageDiagnostics>();
        var product = diagnostics.ExplainPage(typeof(HostPage));
        Assert.Equal(PageAdmissionKind.ProductAssembly, product.AdmissionKind);
        Assert.True(product.IsEnabled);
        Assert.Equal(UISurface.Product, product.Surface);
        Assert.Null(product.OwnerModuleId);
        Assert.Equal(["explain/host"], product.DeclaredRoutes);
        Assert.Null(product.PrimaryRoute);
        Assert.Empty(product.NavigationDestinations);
        foreach (var (type, route) in new[] { (typeof(ErrorPage), ErrorPage.PAGE_URL), (typeof(NotFoundPage), NotFoundPage.PAGE_URL) })
        {
            var system = diagnostics.ExplainPage(type);
            Assert.Equal(PageAdmissionKind.System, system.AdmissionKind);
            Assert.True(system.IsEnabled);
            Assert.Null(system.OwnerModuleId);
            Assert.Null(system.Surface);
            Assert.Equal([route.Trim('/')], system.DeclaredRoutes);
            Assert.Null(system.PrimaryRoute);
            Assert.Equal(system.AdmissionKind, JsonSerializer.Deserialize<PageExplanation>(JsonSerializer.Serialize(system))!.AdmissionKind);
        }

        await using var other = await new Factory(builder => builder.AddUIHost()).CreateAsync(cancellationToken: Token);
        var absent = other.Services.GetRequiredService<PageDiagnostics>().ExplainPage(typeof(HostPage));
        Assert.Equal(PageAdmissionKind.Unregistered, absent.AdmissionKind);
        Assert.Null(absent.OwnerModuleId);
        Assert.False(absent.IsEnabled);
        Assert.Equal(["explain/host"], absent.DeclaredRoutes);
    }

    [Fact]
    public async Task ExplainPage_WhenAttributesAreInherited_ShouldMatchRuntimeWithoutInvokingRequirements()
    {
        await using var app = await new Factory(builder =>
            builder.AddUIHost(options => options.AddPageAssembly(typeof(RestrictedPage).Assembly))).CreateAsync(cancellationToken: Token);
        var diagnostics = app.Services.GetRequiredService<PageDiagnostics>();
        await using var scope = app.CreateScope(Token);
        var evaluator = scope.Resolve<PageAccessEvaluator>();

        var restricted = diagnostics.ExplainPage(typeof(RestrictedPage));
        Assert.False(restricted.AllowsAnonymous);
        Assert.Equal(["reports"], restricted.AuthorizePolicies);
        Assert.Equal(["editor", "reader"], restricted.AuthorizeRoles);
        Assert.Equal(["cookie", "secondary"], restricted.AuthorizeAuthenticationSchemes);
        Assert.True(restricted.HasAdditionalRequirements);
        Assert.Equal(PageAccessStatus.Forbidden, (await evaluator.EvaluatePageAsync(typeof(RestrictedPage), Token)).Status);

        var anonymous = diagnostics.ExplainPage(typeof(AnonymousPage));
        Assert.True(anonymous.AllowsAnonymous);
        Assert.Equal(["reports"], anonymous.AuthorizePolicies);
        Assert.Equal(["editor", "reader"], anonymous.AuthorizeRoles);
        Assert.True(anonymous.HasAdditionalRequirements);
        Assert.Equal(PageAccessStatus.Allowed, (await evaluator.EvaluatePageAsync(typeof(AnonymousPage), Token)).Status);
        Assert.False(diagnostics.ExplainPage(typeof(HostPage)).HasAdditionalRequirements);
    }

    private static void ConfigureConsole(IMonicaBuilder builder)
    {
        builder.AddAuthorization(auth =>
        {
            auth.AddPermissions("Reports", PermissionScope.Operational, group =>
            {
                group.Read("Reports.Read").SupportsResource<string>();
                group.Read("Reports.Export");
            });
            auth.For("Reports.Read").RequireAuthenticated();
        });
        builder.AddModule<ReportsModule, ReportsOptions>();
        builder.AddUIConsole(options => options.ConfigureNavigation(registry =>
            registry.AddPage<HostPage>(new() { Title = UIRegistryText.Literal("Host page") })));
    }

    private sealed class Factory(Action<IMonicaBuilder> configure) : MonicaTestApplicationFactory<PageDiagnosticsTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType => static _ => false;
        protected override void ConfigureMonica(IMonicaBuilder builder) => configure(builder);

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddAuthorization(options => options.AddPolicy("reports", policy => policy.RequireAuthenticatedUser()));
        }
    }

    private sealed class ReportsModule : MonicaModule<ReportsOptions>
    {
        public override void Describe(ModuleDescriptor module)
        {
            module.Require<ReportsDependency>();
            module.Require<ModuleUIConsole, ModuleUIConsoleOption>(options => options.ConfigureNavigation(registry =>
            {
                var category = registry.RegisterCategory("Example.Reports", "Reports");
                registry.AddPage<ReportsPage>(new()
                {
                    Title = UIRegistryText.Localized<SharedResource>("Reports:Title", "localized fallback"),
                    Description = UIRegistryText.Localized<SharedResource>("Reports:Details"),
                    PrimaryRoute = "/explain/reports/",
                    RequiredPermissions = ["reports.read", "Reports.Read", "Reports.Export"],
                    HomePriority = 20,
                    DefaultFocusMode = true,
                    Navigation =
                    [
                        new(category, Order: 20)
                        {
                            Route = "/explain/reports/charts",
                            Title = UIRegistryText.Literal("Charts"),
                            Description = UIRegistryText.Literal("Chart details")
                        },
                        new(category, "table", 10)
                    ]
                });
            }, focusScope: "/reports/"));
        }
    }

    private sealed class ReportsOptions : ModuleOptions<ReportsModule>;
    private sealed class ReportsDependency : MonicaModule<ReportsDependencyOptions>;
    private sealed class ReportsDependencyOptions : ModuleOptions<ReportsDependency>;

    [Route("/explain/reports/{id}")]
    [Route("/explain/reports/charts")]
    [Route("/explain/reports")]
    private sealed class ReportsPage : ComponentBase;

    [Route("/explain/host")]
    private sealed class HostPage : ComponentBase;

    [Route("/explain/restricted")]
    [Authorize(Policy = "reports", Roles = "reader, editor", AuthenticationSchemes = "secondary, cookie")]
    [Additional]
    private class RestrictedPage : ComponentBase;

    [Route("/explain/anonymous")]
    [AllowAnonymous]
    private sealed class AnonymousPage : RestrictedPage;

    private sealed class AdditionalAttribute : Attribute, IAuthorizationRequirementData
    {
        public IEnumerable<IAuthorizationRequirement> GetRequirements() =>
            throw new InvalidOperationException("Static diagnostics must not resolve requirements.");
    }
}
