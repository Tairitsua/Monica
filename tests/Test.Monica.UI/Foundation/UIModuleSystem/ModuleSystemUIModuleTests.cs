using Monica.Core.Authorization;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity.Extensions;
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
    public async Task AddModuleSystemUI_ShouldPublishProtectedPageUsingSharedAccessPolicy()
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
        workbenchPages.Should().HaveCount(7)
            .And.OnlyContain(definition => definition.RequiredPermission == page.RequiredPermission);
        workbenchPages.Select(static definition => definition.Route).Should().BeEquivalentTo(
            route,
            $"{route}/overview",
            $"{route}/performance",
            $"{route}/modules",
            $"{route}/dependencies",
            $"{route}/discovery",
            $"{route}/permissions");
        var workbenchCategory = catalog.GetNavigationCategories()
            .Single(definition => definition.Id == BuiltInNavigationCategoryIds.Module);
        workbenchCategory.ParentId.Should().Be(BuiltInNavigationCategoryIds.Platform);
        catalog.GetNavItems().Count(item => item.CategoryId == workbenchCategory.Id).Should().Be(6);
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

    private static WebApplication Compose(bool configurePipeline = false)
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
