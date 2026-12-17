using System.Globalization;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.AI.UI.Pages;
using Monica.Core.Localization.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.DevOps.UI.FileOps.Pages;
using Monica.DevOps.UI.Git.Pages;
using Monica.Markdown.UI.Pages;
using Monica.Modules;
using Monica.ServiceDiscovery.UI.Pages;
using Monica.Core.UI.Pages;
using Monica.UI.Hosting;
using Monica.UI.Pages;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Monica.WebApi.UI.Pages;
using Xunit;

namespace Test.Monica.UI.Shell.Support;

public sealed class PageRegistryTests
{
    [Fact]
    public async Task ConfigureNavigation_WhenSwaggerDependencyIsDisabled_ShouldSkipItsCallbackAndKeepHostPages()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddMonica(static monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddSwaggerUI();
            monica.AddSwagger().Disable("Swagger is disabled for this host");
            monica.AddUIConsole(options => options.ConfigureNavigation(registry =>
                registry.AddPage<HostFirstPage>(new() { Title = UIRegistryText.Literal("Host First") })));
        });

        await using var app = builder.Build();
        app.UseMonica();
        app.MapMonica();

        var pages = app.Services.GetRequiredService<IPageCatalog>();
        Assert.False(pages.IsComponentEnabled(typeof(UISwaggerPage)));
        var hostPage = Assert.Single(pages.GetRegisteredPages());
        Assert.Equal(typeof(HostFirstPage), hostPage.ComponentType);
        Assert.Null(hostPage.OwnerModuleType);
        Assert.Empty(pages.GetNavItems());
    }

    private static PageRegistry CreateConsoleRegistry()
    {
        var registry = TestPagePermissions.Registry(["Example.View"], typeof(ThirdPartyResource), typeof(SecondResource));
        ConsoleCategories.Register(registry);
        return registry;
    }

    [Fact]
    public void ProductPages_DoNotRequireConsoleCategories()
    {
        var registry = TestPagePermissions.Registry();
        registry.AddHostPageAssembly(typeof(TestPage).Assembly);
        registry.Seal();

        Assert.Empty(registry.GetNavigationCategories());
        Assert.Equal(UISurface.Product, registry.GetSurface(typeof(TestPage)));
        Assert.Null(registry.GetSurface(typeof(ErrorPage)));
    }

    [Fact]
    public void Seal_WhenPageWouldHaveTwoDocuments_ReportsTheConflictingComponent()
    {
        var registry = TestPagePermissions.Registry();
        registry.AddPage<TestPage>(new() { Title = UIRegistryText.Literal("Admin") });
        registry.AddHostPageAssembly(typeof(TestPage).Assembly);
        var error = Assert.Throws<InvalidOperationException>(registry.Seal);
        Assert.Contains(nameof(TestPage), error.Message);
    }

    [Fact]
    public void AddPage_WhenModuleOwnsResources_ShouldResolveThroughCurrentHostCatalog()
    {
        var registry = CreateConsoleRegistry();
        var categoryId = registry.RegisterLocalizedCategory<ThirdPartyResource>(
            "Tairitsua.Monica.GachaPool",
            "Navigation:Category",
            order: 450,
            descriptionKey: "Navigation:CategoryDescription");
        registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Localized<ThirdPartyResource>("Navigation:Title"),
            Description = UIRegistryText.Localized<ThirdPartyResource>("Navigation:PageDescription"),
            Navigation = [new(categoryId)]
        });
        registry.Seal();

        var page = registry.GetRegisteredPages().Single();
        var navigationItem = registry.GetNavItems().Single();
        var category = registry.GetNavigationCategories().Single(item => item.Id == categoryId);
        var firstHostCatalog = new HostLocalizationCatalog("first-host");
        var secondHostCatalog = new HostLocalizationCatalog("second-host");

        page.DisplayName.ResourceType.Should().Be(typeof(ThirdPartyResource));
        page.ResolveDisplayName(firstHostCatalog)
            .Should().Be("first-host:ThirdPartyResource:Navigation:Title");
        category.ResolveDisplayName(firstHostCatalog)
            .Should().Be("first-host:ThirdPartyResource:Navigation:Category");
        category.ResolveDescription(firstHostCatalog)
            .Should().Be("first-host:ThirdPartyResource:Navigation:CategoryDescription");
        category.ResolveDescription(secondHostCatalog)
            .Should().Be("second-host:ThirdPartyResource:Navigation:CategoryDescription");
        page.Description!.ResourceType.Should().Be(typeof(ThirdPartyResource));
        page.ResolveDescription(firstHostCatalog)
            .Should().Be("first-host:ThirdPartyResource:Navigation:PageDescription");
        navigationItem.Page.ResolveDescription(secondHostCatalog)
            .Should().Be("second-host:ThirdPartyResource:Navigation:PageDescription");
        navigationItem.CategoryId.Should().Be(categoryId);
        navigationItem.ResolveText(firstHostCatalog)
            .Should().Be("first-host:ThirdPartyResource:Navigation:Title");
        navigationItem.ResolveText(secondHostCatalog)
            .Should().Be("second-host:ThirdPartyResource:Navigation:Title");
        firstHostCatalog.RequestedResourceTypes.Should().OnlyContain(type => type == typeof(ThirdPartyResource));
        secondHostCatalog.RequestedResourceTypes.Should().OnlyContain(type => type == typeof(ThirdPartyResource));
    }

    [Fact]
    public void AddPage_WhenDescriptionsAreLiteral_ShouldResolveWithoutRequestingResources()
    {
        var registry = CreateConsoleRegistry();
        var categoryId = registry.RegisterCategory(
            "package.diagnostics", "Diagnostics", description: "Inspect package runtime behavior.");
        registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Literal("Runtime"),
            Description = UIRegistryText.Literal("Trace operations and failures."),
            Navigation = [new(categoryId)]
        });
        registry.Seal();
        var catalog = new HostLocalizationCatalog("host");

        var group = NavigationTreeBuilder.Build(registry.GetNavigationCategories(), registry.GetNavItems(), catalog)
            .Should().ContainSingle().Subject;

        group.Description.Should().Be("Inspect package runtime behavior.");
        group.Items.Single().Page.ResolveDescription(catalog).Should().Be("Trace operations and failures.");
        catalog.RequestedResourceTypes.Should().BeEmpty();
    }

    [Fact]
    public void AddPage_WhenDescriptionsAreOmitted_ShouldPublishNoDescription()
    {
        var registry = CreateConsoleRegistry();
        var categoryId = registry.RegisterCategory("package.extra", "Extra");
        registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Literal("Extra"),
            Navigation = [new(categoryId)]
        });
        registry.Seal();
        var catalog = new HostLocalizationCatalog("host");

        var group = NavigationTreeBuilder.Build(registry.GetNavigationCategories(), registry.GetNavItems(), catalog)
            .Should().ContainSingle().Subject;

        group.Description.Should().BeNull();
        group.Items.Single().Page.Description.Should().BeNull();
        group.Items.Single().Page.ResolveDescription(catalog).Should().BeNull();
        registry.GetNavigationCategories().Single(category => category.Id == categoryId)
            .ResolveDescription(catalog).Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Register_WhenOptionalDescriptionIsBlank_ShouldRejectStartupContribution(string blank)
    {
        var registry = CreateConsoleRegistry();
        var literalCategory = () => registry.RegisterCategory("package.literal", "Literal", description: blank);
        var localizedCategory = () => registry.RegisterLocalizedCategory<ThirdPartyResource>(
            "package.localized", "Navigation:Category", descriptionKey: blank);
        var literalPage = () => registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Literal("Literal"),
            Description = UIRegistryText.Literal(blank)
        });
        var localizedPage = () => registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Localized<ThirdPartyResource>("Navigation:Title"),
            Description = UIRegistryText.Localized<ThirdPartyResource>(blank)
        });

        literalCategory.Should().Throw<ArgumentException>().WithParameterName("description");
        localizedCategory.Should().Throw<ArgumentException>().WithParameterName("descriptionKey");
        literalPage.Should().Throw<ArgumentException>().WithParameterName("text");
        localizedPage.Should().Throw<ArgumentException>().WithParameterName("key");
    }

    [Fact]
    public void AddPage_WithAccessPolicy_ShouldPublishOnePolicyIdentityForPageAndNavigation()
    {
        var registry = CreateConsoleRegistry();
        registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Localized<ThirdPartyResource>("Navigation:Title"),
            RequiredPermissions = ["Example.View"],
            Navigation = [new(BuiltInNavigationCategoryIds.Uncategorized)]
        });
        registry.Seal();

        var page = registry.GetRegisteredPages().Single();
        var navigation = registry.GetNavItems().Single();

        page.RequiredPermissions.Should().Equal("Example.View");
        navigation.Page.Should().BeSameAs(page);
    }

    [Fact]
    public void AddPage_WhenRequiredPermissionIsInvalid_ShouldRejectStartupRegistration()
    {
        var registry = CreateConsoleRegistry();

        registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Literal("Invalid policy"),
            RequiredPermissions = ["  "]
        });

        Assert.Throws<ArgumentException>(registry.Seal);
    }

    [Fact]
    public void RegisterLocalizedCategory_WhenDefinitionMatches_ShouldBeIdempotentAcrossCasing()
    {
        var registry = CreateConsoleRegistry();

        var first = registry.RegisterLocalizedCategory<ThirdPartyResource>(
            "Tairitsua.Monica.GachaPool",
            "Navigation:Category",
            order: 450);
        var second = registry.RegisterLocalizedCategory<ThirdPartyResource>(
            "tairitsua.monica.gachapool",
            "Navigation:Category",
            order: 450);
        registry.Seal();

        second.Should().Be(first);
        registry.GetNavigationCategories().Count(item => item.Id == first).Should().Be(1);
    }

    [Fact]
    public void RegisterLocalizedCategory_WhenDefinitionConflicts_ShouldRejectCollision()
    {
        var registry = CreateConsoleRegistry();
        registry.RegisterLocalizedCategory<ThirdPartyResource>(
            "Tairitsua.Monica.GachaPool",
            "Navigation:Category",
            order: 450);

        var act = () => registry.RegisterLocalizedCategory<SecondResource>(
            "tairitsua.monica.gachapool",
            "Navigation:DifferentCategory",
            order: 451);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*tairitsua.monica.gachapool*different label, resource, order, parent, icon, or description*");
    }

    [Fact]
    public void RegisterCategory_WhenDescriptionChanges_ShouldRejectConflictingMetadata()
    {
        var registry = CreateConsoleRegistry();
        var categoryId = registry.RegisterCategory("package.literal", "Literal", description: "First purpose.");
        registry.RegisterCategory("PACKAGE.LITERAL", "Literal", description: "First purpose.").Should().Be(categoryId);
        registry.RegisterLocalizedCategory<ThirdPartyResource>(
            "package.localized", "Navigation:Category", descriptionKey: "Navigation:FirstDescription");

        var literalConflict = () => registry.RegisterCategory(
            "package.literal", "Literal", description: "Second purpose.");
        var localizedConflict = () => registry.RegisterLocalizedCategory<ThirdPartyResource>(
            "package.localized", "Navigation:Category", descriptionKey: "Navigation:SecondDescription");

        literalConflict.Should().Throw<InvalidOperationException>().WithMessage("*description*");
        localizedConflict.Should().Throw<InvalidOperationException>().WithMessage("*description*");
    }

    [Fact]
    public void GetNavItems_WhenPageReferencesUnknownCategory_ShouldFailBeforeRouting()
    {
        var registry = CreateConsoleRegistry();
        registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Localized<ThirdPartyResource>("Navigation:Title"),
            Navigation = [new(NavigationCategoryId.Create("Tairitsua.Monica.GachaPool"))]
        });

        var act = registry.Seal;

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*unregistered category*tairitsua.monica.gachapool*");
    }

    [Fact]
    public void RegisterCategory_WhenParentIsRegisteredLater_ShouldPublishParentAndIcon()
    {
        var registry = CreateConsoleRegistry();
        var parentId = NavigationCategoryId.Create("package.parent");
        var childId = registry.RegisterCategory("package.child", "Child", parentId: parentId, icon: "child-icon");
        registry.RegisterCategory(parentId.Value, "Parent");
        registry.Seal();

        var child = registry.GetNavigationCategories().Single(category => category.Id == childId);
        child.ParentId.Should().Be(parentId);
        child.Icon.Should().Be("child-icon");
    }

    [Fact]
    public void Seal_WhenCategoryReferencesMissingParent_ShouldRejectHierarchy()
    {
        var registry = CreateConsoleRegistry();
        registry.RegisterCategory("package.child", "Child", parentId: NavigationCategoryId.Create("package.missing"));

        var act = registry.Seal;

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*unregistered parents*package.missing*");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Seal_WhenCategoryHierarchyContainsCycle_ShouldRejectHierarchy(bool selfReference)
    {
        var registry = CreateConsoleRegistry();
        var firstId = NavigationCategoryId.Create("package.first");
        var secondId = NavigationCategoryId.Create("package.second");
        registry.RegisterCategory(firstId.Value, "First", parentId: selfReference ? firstId : secondId);
        if (!selfReference)
        {
            registry.RegisterCategory(secondId.Value, "Second", parentId: firstId);
        }

        var act = registry.Seal;

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*hierarchy contains a cycle*package.first*");
    }

    [Fact]
    public void RegisterCategory_WhenParentOrIconConflicts_ShouldRejectCollision()
    {
        var registry = CreateConsoleRegistry();
        registry.RegisterCategory("package.child", "Child", icon: "first-icon");

        var changedIcon = () => registry.RegisterCategory("package.child", "Child", icon: "second-icon");
        var changedParent = () => registry.RegisterCategory(
            "package.child", "Child", parentId: BuiltInNavigationCategoryIds.Module, icon: "first-icon");

        changedIcon.Should().Throw<InvalidOperationException>();
        changedParent.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Build_WhenOnlyNestedDestinationIsAuthorized_ShouldRetainAncestorsAndPruneEmptyBranches()
    {
        var registry = CreateConsoleRegistry();
        var rootId = registry.RegisterCategory(
            "package.root", "Root", order: 20, icon: "root-icon", description: "Explore package capabilities.");
        var branchId = registry.RegisterLocalizedCategory<ThirdPartyResource>(
            "package.branch", "Navigation:Category", parentId: rootId,
            descriptionKey: "Navigation:CategoryDescription");
        var leafCategoryId = registry.RegisterCategory("package.leaf", "Leaf", parentId: branchId);
        var deniedCategoryId = registry.RegisterLocalizedCategory<SecondResource>(
            "package.denied", "Navigation:Denied", parentId: rootId,
            descriptionKey: "Navigation:DeniedDescription");
        registry.AddPage<PermittedZetaPage>(new()
        {
            Title = UIRegistryText.Literal("Zeta"),
            Navigation = [new(leafCategoryId, Order: 20)]
        });
        registry.AddPage<PermittedAlphaPage>(new()
        {
            Title = UIRegistryText.Literal("Alpha"),
            Navigation = [new(leafCategoryId, Order: 10)]
        });
        registry.AddPage<DeniedPage>(new()
        {
            Title = UIRegistryText.Literal("Denied"),
            Navigation = [new(deniedCategoryId)]
        });
        registry.Seal();
        var catalog = new HostLocalizationCatalog("host");
        var authorizedItems = registry.GetNavItems().Where(item => item.Route.StartsWith("permitted/", StringComparison.Ordinal)).ToArray();

        var tree = NavigationTreeBuilder.Build(registry.GetNavigationCategories(), authorizedItems, catalog);

        var root = tree.Should().ContainSingle().Subject;
        root.Id.Should().Be(rootId);
        root.Icon.Should().Be("root-icon");
        root.Description.Should().Be("Explore package capabilities.");
        root.Items.Should().BeEmpty();
        var branch = root.Children.Should().ContainSingle().Subject;
        branch.Id.Should().Be(branchId);
        branch.DisplayName.Should().Be("host:ThirdPartyResource:Navigation:Category");
        branch.Description.Should().Be("host:ThirdPartyResource:Navigation:CategoryDescription");
        var leaf = branch.Children.Should().ContainSingle().Subject;
        leaf.Id.Should().Be(leafCategoryId);
        NavigationTreeBuilder.Flatten(tree).Select(static item => item.Href)
            .Should().Equal("/permitted/alpha", "/permitted/zeta");
        catalog.RequestedResourceTypes.Should().NotContain(typeof(SecondResource));
    }

    [Fact]
    public void AddPage_WhenRegistryIsSealed_ShouldRejectLateMutation()
    {
        var registry = CreateConsoleRegistry();
        registry.AddPage<TestPage>(new() { Title = UIRegistryText.Literal("First page") });
        registry.Seal();

        var act = () => registry.AddPage<SecondTestPage>(new() { Title = UIRegistryText.Literal("Second page") });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*sealed*application startup*");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IsComponentEnabled_WhenModuleAssemblyIsDiscovered_ShouldAdmitOnlyRegisteredTypes(bool addToNav)
    {
        var registry = CreateConsoleRegistry();
        registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Literal("First page"),
            Navigation = addToNav ? [new(BuiltInNavigationCategoryIds.Uncategorized)] : []
        });
        registry.Seal();

        Assert.Equal(typeof(TestPage).Assembly, Assert.Single(registry.GetAdditionalAssemblies()));
        registry.IsComponentEnabled(typeof(TestPage)).Should().BeTrue();
        registry.IsComponentEnabled(typeof(SecondTestPage)).Should().BeFalse();
        Assert.Equal(UISurface.Console, registry.GetSurface(typeof(TestPage)));
        Assert.Null(registry.GetSurface(typeof(SecondTestPage)));
    }

    [Fact]
    public void IsComponentEnabled_WhenHostAssemblyIsExplicitlyAdded_ShouldAdmitProductPagesWithoutRegistration()
    {
        var registry = CreateConsoleRegistry();
        registry.AddHostPageAssembly(typeof(TestPage).Assembly);
        registry.Seal();

        registry.GetRegisteredPages().Should().BeEmpty();
        registry.IsComponentEnabled(typeof(TestPage)).Should().BeTrue();
        registry.IsComponentEnabled(typeof(SecondTestPage)).Should().BeTrue();
    }

    [Fact]
    public void IsComponentEnabled_WhenShellHasNoRegisteredPages_ShouldAdmitOnlySystemPages()
    {
        var registry = CreateConsoleRegistry();
        registry.AddHostPageAssembly(typeof(ErrorPage).Assembly);
        registry.Seal();

        registry.GetAdditionalAssemblies().Should().BeEmpty();
        registry.IsComponentEnabled(typeof(ErrorPage)).Should().BeTrue();
        registry.IsComponentEnabled(typeof(NotFoundPage)).Should().BeTrue();
        registry.IsComponentEnabled(typeof(UISystemInfoPage)).Should().BeFalse();
        registry.IsComponentEnabled(typeof(ModuleSystemPage)).Should().BeFalse();
    }

    [Fact]
    public void GetNavigationCategories_ShouldUseExplicitCultureIndependentOrder()
    {
        var registry = CreateConsoleRegistry();
        registry.RegisterLocalizedCategory<ThirdPartyResource>(
            "Tairitsua.Monica.GachaPool",
            "Navigation:Category",
            order: 450);
        registry.Seal();

        var ids = registry.GetNavigationCategories()
            .Where(static category => category.ParentId is null)
            .Select(static category => category.Id)
            .ToArray();

        ids.Should().ContainInOrder(
            BuiltInNavigationCategoryIds.Intelligence,
            BuiltInNavigationCategoryIds.Platform,
            BuiltInNavigationCategoryIds.Monitor,
            BuiltInNavigationCategoryIds.Infrastructure,
            NavigationCategoryId.Create("Tairitsua.Monica.GachaPool"),
            BuiltInNavigationCategoryIds.Documentation,
            BuiltInNavigationCategoryIds.Debug,
            BuiltInNavigationCategoryIds.Uncategorized);
    }

    [Fact]
    public void BuiltInCategories_ShouldNestCapabilitiesUnderStableRootIdentities()
    {
        var registry = CreateConsoleRegistry();
        registry.Seal();
        var categories = registry.GetNavigationCategories().ToDictionary(static category => category.Id);

        categories[BuiltInNavigationCategoryIds.AI].ParentId.Should().Be(BuiltInNavigationCategoryIds.Intelligence);
        categories[BuiltInNavigationCategoryIds.KnowledgeRetrieval].ParentId.Should().Be(BuiltInNavigationCategoryIds.Intelligence);
        categories[BuiltInNavigationCategoryIds.Module].ParentId.Should().Be(BuiltInNavigationCategoryIds.Platform);
        categories[BuiltInNavigationCategoryIds.Configuration].ParentId.Should().Be(BuiltInNavigationCategoryIds.Platform);
        categories[BuiltInNavigationCategoryIds.TaskScheduling].ParentId.Should().Be(BuiltInNavigationCategoryIds.Monitor);
        categories[BuiltInNavigationCategoryIds.Module].Order.Should()
            .BeLessThan(categories[BuiltInNavigationCategoryIds.Configuration].Order);
    }

    [Fact]
    public void ResolveText_WhenResourceDoesNotContainKey_ShouldUseRegisteredFallback()
    {
        var registry = CreateConsoleRegistry();
        registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Localized<ThirdPartyResource>("Navigation:Title"),
            Description = UIRegistryText.Localized<ThirdPartyResource>("Navigation:PageDescription"),
            Navigation = [new(BuiltInNavigationCategoryIds.Uncategorized)]
        });
        registry.Seal();
        var catalog = new HostLocalizationCatalog("host", resourceNotFound: true);
        var navigationItem = registry.GetNavItems().Single();

        navigationItem.ResolveText(catalog).Should().Be("Navigation:Title");
        navigationItem.Page.ResolveDescription(catalog).Should().Be("Navigation:PageDescription");
        navigationItem.CategoryId.Should().Be(BuiltInNavigationCategoryIds.Uncategorized);
    }

    [Fact]
    public void Seal_WhenAnotherComponentOwnsTheRoute_ShouldRejectCollision()
    {
        var registry = CreateConsoleRegistry();
        registry.AddPage<TestPage>(new() { Title = UIRegistryText.Literal("First page") });

        registry.AddPage<CollisionPage>(new() { Title = UIRegistryText.Literal("Second page") });
        var act = registry.Seal;

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*/MOD-A/OVERVIEW*TestPage*CollisionPage*");
    }

    [Fact]
    public void ContributorContract_ShouldBeWriteOnlyAndCannotSealComposition()
    {
        var registry = CreateConsoleRegistry();
        INavigationRegistryBuilder contributor = registry;
        IPageCatalog catalog = registry;

        var readBeforeSeal = catalog.GetNavItems;
        var checkBeforeSeal = () => catalog.IsComponentEnabled(typeof(ErrorPage));

        readBeforeSeal.Should().Throw<InvalidOperationException>()
            .WithMessage("*not available*startup registration*");
        checkBeforeSeal.Should().Throw<InvalidOperationException>();
        contributor.AddPage<TestPage>(new() { Title = UIRegistryText.Literal("First page") });
        registry.Seal();
        catalog.GetRegisteredPages().Should().ContainSingle();
        typeof(INavigationRegistryBuilder).GetMethods().Select(method => method.Name)
            .Should().BeEquivalentTo("RegisterCategory", "RegisterLocalizedCategory", "AddPage");
    }

    [Fact]
    public void GetNavItems_WhenOrdersMatch_ShouldUseRouteAsDeterministicTieBreaker()
    {
        var registry = CreateConsoleRegistry();
        registry.AddPage<ZetaPage>(new()
        {
            Title = UIRegistryText.Literal("Zeta"),
            Navigation = [new(BuiltInNavigationCategoryIds.Uncategorized, Order: 30)]
        });
        registry.AddPage<AlphaPage>(new()
        {
            Title = UIRegistryText.Literal("Alpha"),
            Navigation = [new(BuiltInNavigationCategoryIds.Uncategorized, Order: 30)]
        });
        registry.Seal();

        registry.GetNavItems().Select(static item => item.Href)
            .Should().ContainInOrder("/alpha", "/zeta");
    }

    [Fact]
    public void NavigationCategoryId_Create_ShouldCanonicalizeCasingAndHaveNoInvalidDefault()
    {
        var id = NavigationCategoryId.Create("Tairitsua.Monica.GachaPool");

        id.Value.Should().Be("tairitsua.monica.gachapool");
        id.Should().Be(NavigationCategoryId.Create("TAIRITSUA.MONICA.GACHAPOOL"));
        typeof(NavigationCategoryId).IsValueType.Should().BeFalse();
    }

    [Fact]
    public void CatalogModels_ShouldExposeImmutableState()
    {
        typeof(PageDefinition).GetProperties()
            .Should().OnlyContain(property => property.SetMethod == null);
        typeof(NavigationItem).GetProperties()
            .Should().OnlyContain(property => property.SetMethod == null);
    }

    [Fact]
    public async Task ConfigureNavigation_WhenModulesRegisterPages_ShouldDeriveDistinctModuleFocusScopesFromOwningModule()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddMonica(static monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddModule<FirstFocusScopeTestModule, FirstFocusScopeTestModuleOption>();
            monica.AddModule<SecondFocusScopeTestModule, SecondFocusScopeTestModuleOption>();
            monica.AddUIConsole(static options =>
            {
                options.ConfigureNavigation(static registry =>
                {
                    registry.AddPage<HostFirstPage>(new() { Title = UIRegistryText.Literal("Host First") });
                    registry.AddPage<HostSecondPage>(new() { Title = UIRegistryText.Literal("Host Second") });
                });
                options.ConfigureNavigation(static registry =>
                {
                    registry.AddPage<HostGroupedFirstPage>(new() { Title = UIRegistryText.Literal("Host Grouped A") });
                    registry.AddPage<HostGroupedSecondPage>(new() { Title = UIRegistryText.Literal("Host Grouped B") });
                }, focusScope: "host.workbench");
            });
        });

        await using var app = builder.Build();
        app.UseMonica();
        app.MapMonica();

        var pages = app.Services.GetRequiredService<IPageCatalog>()
            .GetRegisteredPages()
            .ToDictionary(static page => page.PrimaryRoute!, StringComparer.OrdinalIgnoreCase);

        pages["mod-a/overview"].OwnerModuleType.Should().Be(typeof(FirstFocusScopeTestModule));
        pages["mod-b/delegated"].OwnerModuleType.Should().Be(typeof(SecondFocusScopeTestModule));
        pages["host/first"].OwnerModuleType.Should().BeNull();
        pages["host/grouped-b"].OwnerModuleType.Should().BeNull();
        pages["mod-a/overview"].FocusScope.Should().Be(typeof(FirstFocusScopeTestModule).FullName);
        pages["mod-a/detail"].FocusScope.Should().Be(typeof(FirstFocusScopeTestModule).FullName);
        pages["mod-a/delegated"].FocusScope.Should().Be(typeof(FirstFocusScopeTestModule).FullName);
        pages["mod-b/overview"].FocusScope.Should().Be(typeof(SecondFocusScopeTestModule).FullName);
        pages["mod-b/delegated"].FocusScope.Should().Be(typeof(SecondFocusScopeTestModule).FullName);
        pages["mod-a/delegated"].FocusScope.Should().NotBe(pages["mod-b/delegated"].FocusScope);

        // Host contributions scope each page independently unless a shared scope is supplied.
        pages["host/first"].FocusScope.Should().Be("host/first");
        pages["host/second"].FocusScope.Should().Be("host/second");
        pages["host/grouped-a"].FocusScope.Should().Be("host.workbench");
        pages["host/grouped-b"].FocusScope.Should().Be("host.workbench");
    }

    [Fact]
    public void ConfigureNavigation_WhenExplicitFocusScopeIsProvided_ShouldShareAcrossCompanionModulesAndAllowPageOverride()
    {
        var consoleOptions = new ModuleUIConsoleOption();
        FirstModuleContributor.RegisterShared(consoleOptions, " /shared.workbench/ ");
        SecondModuleContributor.RegisterShared(consoleOptions, "shared.workbench");

        var registry = CreateConsoleRegistry();
        consoleOptions.ApplyNavigation(registry, _ => true);
        registry.Seal();

        var pages = registry.GetRegisteredPages().ToDictionary(static page => page.PrimaryRoute!, StringComparer.OrdinalIgnoreCase);

        pages["shared/primary"].FocusScope.Should().Be("shared.workbench");
        pages["shared/companion"].FocusScope.Should().Be("shared.workbench");
        pages["shared/standalone"].FocusScope.Should().Be("standalone.scope");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("/")]
    [InlineData(" /// ")]
    public void Register_WhenExplicitFocusScopeIsBlankOrSlashesOnly_ShouldRejectStartupContribution(string invalidScope)
    {
        var registry = CreateConsoleRegistry();
        var options = new ModuleUIConsoleOption();

        registry.AddPage<TestPage>(new() { Title = UIRegistryText.Literal("Literal"), FocusScope = invalidScope });
        var contribution = () => options.ConfigureNavigation(static _ => { }, focusScope: invalidScope);

        var seal = registry.Seal;
        seal.Should().Throw<ArgumentException>().WithParameterName("focusScope");
        contribution.Should().Throw<ArgumentException>().WithParameterName("focusScope");
    }

    [Fact]
    public async Task RealUiModules_ShouldIsolateIndependentModulesAndUnifySharedWorkbenches()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddMonica(static monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddGitUI();
            monica.AddFileOpsUI();
            monica.AddSwaggerUI();
            monica.AddMarkdownUI();
            monica.AddServiceDiscovery().UseMemoryStorage();
            monica.AddServiceDiscoveryUI();
            monica.AddRAG().UseVectorStoreInMemoryProvider();
            monica.AddRAGUI();
        });

        await using var app = builder.Build();
        app.UseMonica();
        app.MapMonica();

        var pages = app.Services.GetRequiredService<IPageCatalog>().GetRegisteredPages();
        string ScopeOf<TPage>() => pages.First(page => page.ComponentType == typeof(TPage)).FocusScope;

        // Same assembly (Monica.DevOps.UI), distinct UI modules -> distinct focus scopes; routes inside Git share one scope.
        pages.Where(page => page.ComponentType == typeof(UIGitRepositoriesPage)
                         || page.ComponentType == typeof(UIGitSyncHistoryPage)
                         || page.ComponentType == typeof(UIGitCredentialsPage))
            .Select(static page => page.FocusScope)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Should().ContainSingle().Which.Should().Be(typeof(ModuleGitUI).FullName);
        ScopeOf<UIFileOpsPage>().Should().Be(ScopeOf<UIFileOpsPolicyPage>());
        ScopeOf<UIGitRepositoriesPage>().Should().NotBe(ScopeOf<UIFileOpsPage>());

        // Same navigation category (Documentation), distinct UI modules -> distinct focus scopes.
        ScopeOf<UISwaggerPage>().Should().Be(typeof(ModuleSwaggerUI).FullName);
        ScopeOf<UIMarkdownPage>().Should().Be(typeof(ModuleMarkdownUI).FullName);
        ScopeOf<UISwaggerPage>().Should().NotBe(ScopeOf<UIMarkdownPage>());

        // Companion modules sharing DiscoveryWorkbench -> unified focus scope.
        ScopeOf<UIServiceDiscoveryPage>().Should().Be(ScopeOf<UIServiceDiscoveryEndpointsPage>());
        ScopeOf<UIServiceDiscoveryHostPage>().Should().Be(ScopeOf<UIServiceDiscoveryEndpointsPage>());

        // Companion modules sharing KnowledgeRetrievalWorkspace -> unified focus scope.
        ScopeOf<KnowledgeBaseManagePage>().Should().Be(ScopeOf<RAGManagePage>());
        ScopeOf<RAGDebugPage>().Should().Be(ScopeOf<KnowledgeBaseManagePage>());
        ScopeOf<RAGChunkersPage>().Should().Be(ScopeOf<KnowledgeBaseManagePage>());
    }

    [Route("/MOD-A/OVERVIEW/")]
    private sealed class CollisionPage : ComponentBase;

    [Route("/mod-a/overview")]
    private sealed class TestPage : ComponentBase;

    [Route("/mod-a/detail")]
    private sealed class SecondTestPage : ComponentBase;

    [Route("/mod-a/delegated")]
    private sealed class ThirdTestPage : ComponentBase;

    [Route("/mod-b/overview")]
    private sealed class FourthTestPage : ComponentBase;

    [Route("/mod-b/delegated")]
    private sealed class FifthTestPage : ComponentBase;

    [Route("/host/first")]
    private sealed class HostFirstPage : ComponentBase;

    [Route("/host/second")]
    private sealed class HostSecondPage : ComponentBase;

    [Route("/host/grouped-a")]
    private sealed class HostGroupedFirstPage : ComponentBase;

    [Route("/host/grouped-b")]
    private sealed class HostGroupedSecondPage : ComponentBase;

    [Route("/shared/primary")]
    private sealed class PrimaryPage : ComponentBase;

    [Route("/shared/standalone")]
    private sealed class StandalonePage : ComponentBase;

    [Route("/shared/companion")]
    private sealed class CompanionPage : ComponentBase;

    [Route("/permitted/zeta")]
    private sealed class PermittedZetaPage : ComponentBase;

    [Route("/permitted/alpha")]
    private sealed class PermittedAlphaPage : ComponentBase;

    [Route("/denied")]
    private sealed class DeniedPage : ComponentBase;

    [Route("/alpha")]
    private sealed class AlphaPage : ComponentBase;

    [Route("/zeta")]
    private sealed class ZetaPage : ComponentBase;

    private sealed class FirstFocusScopeTestModuleOption : ModuleOptions<FirstFocusScopeTestModule>;

    private sealed class FirstFocusScopeTestModule : MonicaModule<FirstFocusScopeTestModuleOption>, IUIModule
    {
        public override void Describe(ModuleDescriptor module)
        {
            var detailTitle = "Detail";
            module.Require<ModuleUIConsole, ModuleUIConsoleOption>(options =>
            {
                options.ConfigureNavigation(RegisterStatic);
                options.ConfigureNavigation(registry =>
                    registry.AddPage<SecondTestPage>(new() { Title = UIRegistryText.Literal(detailTitle) }));
                options.ConfigureNavigation(ExternalNavigationHelper.RegisterModADelegated);
            });
        }

        private static void RegisterStatic(INavigationRegistryBuilder registry) =>
            registry.AddPage<TestPage>(new()
            {
                Title = UIRegistryText.Literal("Overview"),
                Navigation = [new(BuiltInNavigationCategoryIds.Documentation)]
            });
    }

    private sealed class SecondFocusScopeTestModuleOption : ModuleOptions<SecondFocusScopeTestModule>;

    private sealed class SecondFocusScopeTestModule : MonicaModule<SecondFocusScopeTestModuleOption>, IUIModule
    {
        public override void Describe(ModuleDescriptor module)
        {
            module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static options =>
            {
                options.ConfigureNavigation(static registry =>
                    registry.AddPage<FourthTestPage>(new()
                    {
                        Title = UIRegistryText.Literal("Module B Overview"),
                        Navigation = [new(BuiltInNavigationCategoryIds.Documentation)]
                    }));
                options.ConfigureNavigation(ExternalNavigationHelper.RegisterModBDelegated);
            });
        }
    }

    private static class ExternalNavigationHelper
    {
        public static void RegisterModADelegated(INavigationRegistryBuilder registry) =>
            registry.AddPage<ThirdTestPage>(new() { Title = UIRegistryText.Literal("Delegated A") });

        public static void RegisterModBDelegated(INavigationRegistryBuilder registry) =>
            registry.AddPage<FifthTestPage>(new() { Title = UIRegistryText.Literal("Delegated B") });
    }

    private sealed class FirstModuleContributor
    {
        public static void RegisterShared(ModuleUIConsoleOption options, string sharedScope)
        {
            options.ConfigureNavigation(static registry =>
            {
                registry.AddPage<PrimaryPage>(new() { Title = UIRegistryText.Literal("Primary") });
                registry.AddPage<StandalonePage>(new()
                {
                    Title = UIRegistryText.Literal("Standalone"),
                    FocusScope = " /standalone.scope/ "
                });
            }, focusScope: sharedScope);
        }
    }

    private sealed class SecondModuleContributor
    {
        public static void RegisterShared(ModuleUIConsoleOption options, string sharedScope)
        {
            options.ConfigureNavigation(static registry =>
                registry.AddPage<CompanionPage>(new() { Title = UIRegistryText.Literal("Companion") }),
                focusScope: sharedScope);
        }
    }

    private sealed class ThirdPartyResource : ILocalizationResource;

    private sealed class SecondResource : ILocalizationResource;

    private sealed class HostLocalizationCatalog(string hostName, bool resourceNotFound = false)
        : ILocalizationCatalog
    {
        public List<Type> RequestedResourceTypes { get; } = [];

        public bool IsRegistered(Type resourceType) => resourceType == typeof(ThirdPartyResource) || resourceType == typeof(SecondResource);

        public IStringLocalizer For<TResource>() where TResource : class, ILocalizationResource
        {
            return For(typeof(TResource));
        }

        public IStringLocalizer For(Type resourceType)
        {
            RequestedResourceTypes.Add(resourceType);
            return new HostStringLocalizer(hostName, resourceType, resourceNotFound);
        }

        public string Get<TResource>(string key) where TResource : class, ILocalizationResource
        {
            return For<TResource>()[key].Value;
        }

        public string Get<TResource>(string key, params object[] arguments)
            where TResource : class, ILocalizationResource
        {
            return For<TResource>()[key, arguments].Value;
        }
    }

    private sealed class HostStringLocalizer(string hostName, Type resourceType, bool resourceNotFound)
        : IStringLocalizer
    {
        public LocalizedString this[string name] => new(
            name,
            $"{hostName}:{resourceType.Name}:{name}",
            resourceNotFound);

        public LocalizedString this[string name, params object[] arguments] => new(
            name,
            $"{hostName}:{resourceType.Name}:{string.Format(CultureInfo.InvariantCulture, name, arguments)}",
            resourceNotFound);

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures)
        {
            return [];
        }

        public IStringLocalizer WithCulture(CultureInfo culture)
        {
            return this;
        }
    }
}
