using Monica.Core.Authorization;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity.Diagnostics.Facades;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Core.UI.Localization;
using Monica.Core.UI.Pages;
using Monica.UI.Authorization;
using Monica.UI.Routing;
using Xunit;

namespace Test.Monica.UI.ModuleSystem;

public sealed class ModuleSystemUIModuleTests
{
    [Fact]
    public async Task AddModuleSystemUI_ShouldPublishSeparateCatalogAndDiagnosticsRouteGroups()
    {
        await using var app = Compose(configurePipeline: true);
        var catalog = app.Services.GetRequiredService<IPageCatalog>();
        var route = WorkbenchRoutes.Modules.Trim('/');
        var page = Assert.Single(catalog.GetRegisteredPages(), definition => definition.ComponentType == typeof(ModuleSystemPage));
        page.PrimaryRoute.Should().Be(route);
        page.DisplayName.ResourceType.Should().Be(typeof(ModuleSystemResource));
        page.RequiredPermissions.Should().Equal(ModuleSystemPermissions.View);
        page.RouteTemplates.Should().BeEquivalentTo(
            route,
            $"{route}/performance",
            $"{route}/catalog",
            $"{route}/discovery");
        var catalogPage = Assert.Single(catalog.GetRegisteredPages(), definition => definition.ComponentType == typeof(ModuleSystemCatalogPage));
        catalogPage.RequiredPermissions.Should().Equal(ModuleSystemPermissions.ViewCatalog);
        catalogPage.RouteTemplates.Should().Equal($"{route}/dependencies");
        var permissions = Assert.Single(catalog.GetNavItems(), item => item.Page.ComponentType == typeof(ServicePermissionsPage));
        permissions.Href.Should().Be(WorkbenchRoutes.Permissions);
        permissions.CategoryId.Should().Be(BuiltInNavigationCategoryIds.Platform);
        permissions.Page.RequiredPermissions.Should().Equal(ModuleSystemPermissions.ViewCatalog);
        var workbenchCategory = catalog.GetNavigationCategories()
            .Single(definition => definition.Id == BuiltInNavigationCategoryIds.Module);
        workbenchCategory.ParentId.Should().Be(BuiltInNavigationCategoryIds.Platform);
        catalog.GetNavItems().Where(item => item.CategoryId == workbenchCategory.Id)
            .Select(item => item.Route).Should().Equal(
                route,
                $"{route}/performance",
                $"{route}/catalog",
                $"{route}/dependencies",
                $"{route}/discovery");
    }

    [Fact]
    public async Task CatalogReader_ShouldSeeTopologyAndReasonsWithoutAccessToDiagnostics()
    {
        await using var app = Compose(configurePipeline: true, catalogOnly: true);
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var access = services.GetRequiredService<IPageAccess>();
        var ct = TestContext.Current.CancellationToken;
        Assert.True(await access.IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.ModuleDependencies, ct));
        Assert.True(await access.IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.Permissions, ct));
        Assert.False(await access.IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.Modules, ct));

        var facade = services.GetRequiredService<ModuleDiagnosticsFacade>();
        var catalog = (await facade.GetCatalogAsync(TestContext.Current.CancellationToken)).Data!;
        Assert.NotEmpty(catalog.Modules);
        Assert.NotEmpty(catalog.Topology.Edges);
        Assert.All(catalog.Modules, module =>
        {
            Assert.Null(module.DisabledReason);
            Assert.Null(module.WebHostRequirementReason);
        });
        Assert.Equal("CatalogOnly", catalog.Permissions.Single(p => p.Permission == ModuleSystemPermissions.View).ReasonCode);
        Assert.True((await facade.GetSnapshotAsync()).IsFailure());
        Assert.True((await facade.GetPermissionsAsync(TestContext.Current.CancellationToken)).IsFailure());
        Assert.True((await facade.GetAssemblyInventoryAsync()).IsFailure());
        Assert.True((await facade.GetResourceActivationsAsync()).IsFailure());
        Assert.True((await facade.GetModuleOptionsAsync(catalog.Modules[0].ModuleKey)).IsFailure());
        Assert.True((await facade.CreateExportAsync()).IsFailure());
    }

    [Fact]
    public async Task Composition_ShouldRegisterSharedAuthorizerAsScoped()
    {
        await using var app = Compose();
        using var firstScope = app.Services.CreateScope();
        using var secondScope = app.Services.CreateScope();

        var firstAccess = firstScope.ServiceProvider
            .GetRequiredService<IPermissionAuthorizer>();

        firstScope.ServiceProvider.GetRequiredService<IPermissionAuthorizer>()
            .Should().BeSameAs(firstAccess);
        secondScope.ServiceProvider.GetRequiredService<IPermissionAuthorizer>()
            .Should().NotBeSameAs(firstAccess);
    }

    private static WebApplication Compose(bool configurePipeline = false, bool catalogOnly = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ModuleSystemUI).Assembly.GetName().Name
        });
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(options =>
            {
                options.ExcludeDefault();
                options.Add(typeof(ModuleSystemUI).Assembly);
            });
            if (catalogOnly)
            {
                monica.AddAuthorization(auth =>
                {
                    auth.For(ModuleSystemPermissions.ViewCatalog).AllowAnonymous();
                    auth.For(ModuleSystemPermissions.View).Deny("CatalogOnly");
                });
            }
            monica.AddModuleSystemUI();
        });

        var app = builder.Build();
        if (configurePipeline)
        {
            app.UseMonica();
            app.MapMonica();
        }

        return app;
    }
}
