using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Authorization.Models;
using Monica.Core.Localization.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.Shell.Support;

public sealed class PageStartupValidationTests
{
    private static readonly UIRegistryText Title = UIRegistryText.Literal("Reports");

    [Fact]
    public void Seal_WhenComponentHasAliases_ShouldPublishOneImmutableIdentityAndConcreteDestinations()
    {
        var registry = TestPagePermissions.Registry(["Reports.Read", "Reports.Export"]);
        var category = registry.RegisterCategory("example.reports", "Reports");
        var other = registry.RegisterCategory("example.quick", "Quick links");
        string[] permissions = ["Reports.Read", "reports.READ", "Reports.Export"];
        registry.AddPage<ReportsPage>(new()
        {
            Title = Title,
            Description = UIRegistryText.Literal("All reports"),
            PrimaryRoute = "/REPORTS/",
            HomePriority = 1,
            RequiredPermissions = permissions,
            Navigation =
            [
                new(category),
                new(category, "chart", 10)
                {
                    Route = "Reports/Charts/",
                    Title = UIRegistryText.Literal("Charts"),
                    Description = UIRegistryText.Literal("Charts only")
                },
                new(other, Order: 20)
            ]
        });
        registry.Seal();
        permissions[0] = "Changed";

        var page = Assert.Single(registry.GetRegisteredPages());
        Assert.True(registry.TryGetRegisteredPage(typeof(ReportsPage), out var registered));
        Assert.Same(page, registered);
        Assert.Equal(["reports", "reports/charts", "reports/{id:int}"], page.RouteTemplates);
        Assert.Equal("reports", page.PrimaryRoute);
        Assert.Equal("/reports", page.Href);
        Assert.Equal(["Reports.Read", "Reports.Export"], page.RequiredPermissions);
        foreach (var route in page.RouteTemplates)
        {
            Assert.True(registry.TryGetRegisteredPage("/" + route.ToUpperInvariant() + "/", out var alias));
            Assert.Same(page, alias);
        }
        Assert.False(registry.TryGetRegisteredPage("reports/42", out _));
        Assert.False(registry.TryGetRegisteredPage(typeof(DetailPage), out _));

        var items = registry.GetNavItems();
        Assert.Equal(["/reports", "/reports/charts", "/reports"], items.Select(item => item.Href));
        Assert.All(items, item => Assert.Same(page, item.Page));
        Assert.Same(page.DisplayName, items[0].DisplayName);
        Assert.Same(page.Description, items[0].Description);
        Assert.Equal("reports/charts", items[1].Route);
        Assert.Equal("Charts", items[1].DisplayName.Fallback);
        Assert.Equal("Charts only", items[1].Description?.Fallback);
        Assert.Equal(other, items[2].CategoryId);
    }

    [Fact]
    public void Seal_WhenNoDefaultExists_ShouldAllowHiddenTemplatesAndExplicitDestinations()
    {
        var registry = TestPagePermissions.Registry();
        var category = registry.RegisterCategory("example.reports", "Reports");
        registry.AddPage<ReportsPage>(new()
        {
            Title = Title,
            Navigation = [new(category) { Route = "/reports/charts" }]
        });
        registry.AddPage<DetailPage>(new() { Title = Title });
        registry.Seal();

        Assert.All(registry.GetRegisteredPages(), page =>
        {
            Assert.Null(page.PrimaryRoute);
            Assert.Null(page.Href);
            Assert.Equal(page.ComponentType.FullName, page.FocusScope);
        });
        Assert.Equal("reports/charts", Assert.Single(registry.GetNavItems()).Route);
        Assert.True(registry.TryGetRegisteredPage("details/{id}", out var detail));
        Assert.Equal(typeof(DetailPage), detail.ComponentType);
    }

    [Fact]
    public void Seal_WhenComponentHasNoRoute_ShouldRejectRegistration()
    {
        var registry = TestPagePermissions.Registry();
        registry.AddPage<UnroutedPage>(new() { Title = Title });
        Assert.Contains("[Route]", Assert.Throws<InvalidOperationException>(registry.Seal).Message);
    }

    [Fact]
    public void Seal_WhenComponentIsRegisteredTwice_ShouldRejectEvenDistinctPrimaryRoutes()
    {
        var registry = TestPagePermissions.Registry();
        registry.AddPage<ReportsPage>(new() { Title = Title, PrimaryRoute = "reports" });
        registry.AddPage<ReportsPage>(new() { Title = Title, PrimaryRoute = "reports/charts" });
        Assert.Contains("registered more than once", Assert.Throws<InvalidOperationException>(registry.Seal).Message);
    }

    [Theory]
    [InlineData("other", false)]
    [InlineData("reports/{id:int}", false)]
    [InlineData("reports/42", true)]
    [InlineData("reports/{id:int}", true)]
    [InlineData(null, true)]
    public void Seal_WhenDestinationIsInvalid_ShouldRejectUndeclaredParameterizedOrAmbiguousRoutes(string? route, bool navigation)
    {
        var registry = TestPagePermissions.Registry();
        var category = registry.RegisterCategory("example.reports", "Reports");
        registry.AddPage<ReportsPage>(new()
        {
            Title = Title,
            PrimaryRoute = navigation ? null : route,
            Navigation = navigation ? [new(category) { Route = route }] : []
        });

        Assert.Contains(nameof(ReportsPage), Assert.Throws<InvalidOperationException>(registry.Seal).Message);
    }

    [Fact]
    public void Seal_WhenNavigationRepeatsRouteWithinCategory_ShouldRejectConflictingMetadata()
    {
        var registry = TestPagePermissions.Registry();
        var category = registry.RegisterCategory("example.reports", "Reports");
        registry.AddPage<ReportsPage>(new()
        {
            Title = Title,
            PrimaryRoute = "reports",
            Navigation = [new(category), new(category, "chart") { Route = "/REPORTS/" }]
        });
        Assert.Contains("Duplicate navigation destination", Assert.Throws<InvalidOperationException>(registry.Seal).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Seal_WhenHomeHasNoConcretePrimaryRoute_ShouldRejectRegistration(bool parameterizedOnly)
    {
        var registry = TestPagePermissions.Registry();
        var home = new PageRegistration { Title = Title, HomePriority = 0 };
        if (parameterizedOnly) registry.AddPage<DetailPage>(home);
        else registry.AddPage<ReportsPage>(home);
        Assert.Contains("HomePriority", Assert.Throws<InvalidOperationException>(registry.Seal).Message);
    }

    [Theory]
    [InlineData("category")]
    [InlineData("page")]
    [InlineData("page description")]
    [InlineData("entry")]
    [InlineData("entry description")]
    public void Seal_WhenTextReferencesUnregisteredMarker_ShouldIdentifyResourceAndKey(string location)
    {
        var registry = TestPagePermissions.Registry();
        var category = location == "category"
            ? registry.RegisterLocalizedCategory<MissingResource>("example.reports", "Reports:Title",
                descriptionKey: "Reports:Description")
            : registry.RegisterCategory("example.reports", "Reports");
        UIRegistryText? Text(string field) => location == field ? UIRegistryText.Localized<MissingResource>("Reports:Text") : null;
        registry.AddPage<ReportsPage>(new()
        {
            Title = Text("page") ?? Title,
            Description = Text("page description"),
            Navigation = [new(category) { Route = "reports", Title = Text("entry"), Description = Text("entry description") }]
        });

        var message = Assert.Throws<InvalidOperationException>(registry.Seal).Message;
        Assert.Contains(nameof(MissingResource), message);
        Assert.Contains("Reports:", message);
    }

    [Fact]
    public async Task Startup_WhenResourcesAreDiscoveredOrExplicit_ShouldAcceptBothAndKeepUnconfiguredAccessDenied()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new Factory("Reports.Read").CreateAsync(cancellationToken: ct);
        var localization = host.Services.GetRequiredService<ILocalizationCatalog>();
        Assert.True(localization.IsRegistered(typeof(DiscoveredResource)));
        Assert.True(localization.IsRegistered(typeof(ExplicitResource)));
        Assert.False(localization.IsRegistered(typeof(MissingResource)));
        await using var scope = host.CreateScope(ct);
        var decision = await scope.Resolve<PageAccessEvaluator>().EvaluatePageAsync(typeof(ReportsPage), ct);
        Assert.NotEqual(PageAccessStatus.Allowed, decision.Status);
        Assert.True(decision.IsUnconfigured);
        Assert.Equal("Reports.Read", decision.Permission);
    }

    [Theory]
    [InlineData("Reports.Unknown", "Unknown Monica permission")]
    [InlineData("Reports.Required", "requires a resource")]
    [InlineData("Reports.Enforced", "requires a resource")]
    public async Task Startup_WhenPermissionCannotBeCheckedWithoutAResource_ShouldRejectPage(string name, string reason)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new Factory(name).CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains(name, error.Message);
        Assert.Contains(reason, error.Message);
    }

    [Fact]
    public void RouteAccessReturn_WhenRouteIsParameterized_ShouldNotOfferItAsARecoveryLink()
    {
        Assert.Null(new RouteAccessReturnAttribute("/reports/{id:int}").Route);
        Assert.Equal("reports", new RouteAccessReturnAttribute("/reports/").Route);
    }

    private sealed class Factory(string permission) : MonicaTestApplicationFactory<PageStartupValidationTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType => type => type == typeof(DiscoveredResource);

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddLocalization(options => options.AddResource<ExplicitResource>());
            builder.AddAuthorization(options =>
            {
                options.AddPermissions("Reports", PermissionScope.Operational, group =>
                {
                    group.Read("Reports.Read");
                    group.Read("Reports.Required").RequiresResource<string>();
                    group.Read("Reports.Enforced").SupportsResource<string>();
                });
                options.For("Reports.Enforced").RequireAuthenticated()
                    .AddResourceRequirement<string>(new AssertionRequirement(_ => true));
            });
            builder.AddUIConsole(options => options.ConfigureNavigation(registry =>
                registry.AddPage<ReportsPage>(new()
                {
                    Title = UIRegistryText.Localized<DiscoveredResource>("Reports:Title"),
                    Description = UIRegistryText.Localized<ExplicitResource>("Reports:Description"),
                    RequiredPermissions = [permission]
                })));
        }
    }

    [Route("/reports")]
    [Route("/reports/charts")]
    [Route("/reports/{id:int}")]
    private sealed class ReportsPage : ComponentBase;

    [Route("/details/{id}")]
    private sealed class DetailPage : ComponentBase;

    private sealed class UnroutedPage : ComponentBase;
    public sealed class DiscoveredResource : ILocalizationResource;
    private sealed class ExplicitResource : ILocalizationResource;
    private sealed class MissingResource : ILocalizationResource;
}
