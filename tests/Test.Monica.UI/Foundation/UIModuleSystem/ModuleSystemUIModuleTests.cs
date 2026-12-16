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
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.UIModuleSystem;

public sealed class ModuleSystemUIModuleTests
{
    [Fact]
    public async Task AddModuleSystemUI_ShouldPublishSeparateCatalogAndDiagnosticsRouteGroups()
    {
        await using var app = Compose(configurePipeline: true);
        var catalog = app.Services.GetRequiredService<IPageCatalog>();
        var route = ModuleSystemPage.MODULE_SYSTEM_DASHBOARD_URL.Trim('/');
        var page = catalog.GetRegisteredPages().Single(definition => definition.Route == route);

        page.ComponentType.Should().Be(typeof(ModuleSystemPage));
        page.DisplayName.ResourceType.Should().Be(typeof(ModuleSystemResource));
        page.RequiredPermission.Should().Be(ModuleSystemPermissions.View);

        var workbenchPages = catalog.GetRegisteredPages()
            .Where(definition => definition.ComponentType == typeof(ModuleSystemPage))
            .ToArray();
        workbenchPages.Should().HaveCount(5)
            .And.OnlyContain(definition => definition.RequiredPermission == page.RequiredPermission);
        workbenchPages.Select(static definition => definition.Route).Should().BeEquivalentTo(
            route,
            $"{route}/overview",
            $"{route}/performance",
            $"{route}/modules",
            $"{route}/discovery");
        var catalogPages = catalog.GetRegisteredPages()
            .Where(definition => definition.ComponentType == typeof(ModuleSystemCatalogPage)).ToArray();
        catalogPages.Should().HaveCount(2)
            .And.OnlyContain(definition => definition.RequiredPermission == ModuleSystemPermissions.ViewCatalog);
        catalogPages.Select(static definition => definition.Route).Should().BeEquivalentTo(
            $"{route}/dependencies",
            $"{route}/permissions");
        var workbenchCategory = catalog.GetNavigationCategories()
            .Single(definition => definition.Id == BuiltInNavigationCategoryIds.Module);
        workbenchCategory.ParentId.Should().Be(BuiltInNavigationCategoryIds.Platform);
        catalog.GetNavItems().Count(item => item.CategoryId == workbenchCategory.Id).Should().Be(6);
    }

    [Fact]
    public async Task CatalogReader_ShouldSeeTopologyAndReasonsWithoutAccessToDiagnostics()
    {
        await using var app = Compose(configurePipeline: true, catalogOnly: true);
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var access = services.GetRequiredService<PageAccessEvaluator>();
        var root = ModuleSystemPage.MODULE_SYSTEM_DASHBOARD_URL;
        Assert.True(await access.IsAuthorizedAsync(root + "/dependencies", TestContext.Current.CancellationToken));
        Assert.True(await access.IsAuthorizedAsync(root + "/permissions", TestContext.Current.CancellationToken));
        Assert.False(await access.IsAuthorizedAsync(root, TestContext.Current.CancellationToken));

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
