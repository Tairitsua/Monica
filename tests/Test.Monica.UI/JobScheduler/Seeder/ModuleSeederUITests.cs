using Monica.Core.Authorization;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.Pages;
using Monica.JobScheduler.UI.UISeeder.State;
using Monica.Modules;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Seeder;

public sealed class ModuleSeederUITests
{
    [Fact]
    public void Module_ShouldRemainNonWeb()
    {
        var module = new ModuleSeederUI();

        module.Should().BeAssignableTo<IModule>();
        module.Should().BeAssignableTo<IUIModule>();
        module.Should().NotBeAssignableTo<IWebModule>();
    }

    [Fact]
    public async Task AddSeederUI_ShouldComposeRuntimeAndPageDependencies()
    {
        await using var app = Compose();
        var application = app.Services.GetRequiredService<MonicaApplication>();
        var dependencies = GetDirectDependencyTypes(application, typeof(ModuleSeederUI));

        dependencies.Should().Contain(typeof(ModuleSeeder));
        dependencies.Should().Contain(typeof(ModuleLocalization));
        dependencies.Should().Contain(typeof(ModuleUIConsole));
    }

    [Fact]
    public async Task Composition_ShouldRegisterScopedAccessAndScopedSessionFactory()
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

        var firstFactory = firstScope.ServiceProvider.GetRequiredService<SeederPageSessionFactory>();
        firstScope.ServiceProvider.GetRequiredService<SeederPageSessionFactory>()
            .Should().BeSameAs(firstFactory);
        secondScope.ServiceProvider.GetRequiredService<SeederPageSessionFactory>()
            .Should().NotBeSameAs(firstFactory);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DirectAndTransitiveComposition_ShouldPublishTheSameProtectedMonitorNavigation(
        bool useConvenienceEntry)
    {
        await using var app = Compose(
            configurePipeline: true,
            useConvenienceEntry: useConvenienceEntry);
        var catalog = app.Services.GetRequiredService<IPageCatalog>();
        var route = UISeederPage.PAGE_URL.Trim('/');
        var page = catalog.GetRegisteredPages().Single(definition => definition.Route == route);
        var navigation = catalog.GetNavItems().Single(item => item.Href == route);

        page.ComponentType.Should().Be(typeof(UISeederPage));
        page.DisplayName.ResourceType.Should().Be(typeof(SeederResource));
        page.DisplayName.Key.Should().Be("Navigation:Title");
        page.RequiredPermission.Should().Be(SeederPermissions.View);
        navigation.Page.Should().BeSameAs(page);
        navigation.CategoryId.Should().Be(NavigationCategoryId.Create("Monica.JobScheduler.UI.Seeder"));
        catalog.GetNavigationCategories().Single(category => category.Id == navigation.CategoryId)
            .ParentId.Should().Be(BuiltInNavigationCategoryIds.Monitor);
        navigation.Order.Should().Be(15);
    }

    private static WebApplication Compose(
        bool configurePipeline = false,
        bool useConvenienceEntry = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ModuleSeederUI).Assembly.GetName().Name
        });
        builder.Host.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = true;
            options.ValidateOnBuild = true;
        });
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(options =>
            {
                options.ExcludeDefault();
                options.Add(
                    typeof(ModuleSeederUI).Assembly,
                    typeof(ModuleSeeder).Assembly,
                    typeof(ModuleUIConsole).Assembly);
            });
            if (useConvenienceEntry)
            {
                monica.AddSeederUI();
            }
            else
            {
                monica.AddModule<SeederUIConsumerModule, SeederUIConsumerModuleOption>();
            }
        });

        var app = builder.Build();
        if (configurePipeline)
        {
            app.UseMonica();
            app.MapMonica();
        }

        return app;
    }

    private static IReadOnlySet<Type> GetDirectDependencyTypes(
        MonicaApplication application,
        Type moduleType)
    {
        var moduleKey = application.Dependencies.ModuleKeysByType[moduleType];
        return application.Dependencies.DependenciesByModule[moduleKey]
            .Select(dependency => application.Dependencies.ModuleTypesByKey[dependency])
            .ToHashSet();
    }
}

public sealed class SeederUIConsumerModule : MonicaModule<SeederUIConsumerModuleOption>
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleSeederUI>();
    }
}

public sealed class SeederUIConsumerModuleOption : ModuleOptions<SeederUIConsumerModule>;
