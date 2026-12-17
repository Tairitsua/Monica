using System.Globalization;
using AwesomeAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core.Localization.Abstractions;
using Monica.Testing.Localization;
using Monica.UI.Localization;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.Shell.Support;

public sealed class NavigationSearchCatalogTests
{
    [Fact]
    public async Task CreateEntriesAsync_WhenPoliciesRestrictNavigation_ShouldResolveOnlyAuthorizedDestinations()
    {
        var registry = TestPagePermissions.Registry(["Allow", "Deny", "Missing"], typeof(DeniedResource));
        ConsoleCategories.Register(registry);
        var root = registry.RegisterCategory("package.operations", "Operations");
        var deniedBranch = registry.RegisterLocalizedCategory<DeniedResource>(
            "package.denied", "Category:Title", parentId: root, descriptionKey: "Category:Description");
        registry.AddPage<PublicPage>(new()
        {
            Title = UIRegistryText.Literal("Public"),
            Navigation = [new(root) { Route = "search/public" }]
        });
        registry.AddPage<PermittedPage>(new()
        {
            Title = UIRegistryText.Literal("Permitted"),
            RequiredPermissions = ["Allow"],
            Navigation = [new(root)]
        });
        registry.AddPage<DeniedPage>(new()
        {
            Title = UIRegistryText.Localized<DeniedResource>("Page:Title"),
            Description = UIRegistryText.Localized<DeniedResource>("Page:Description"),
            RequiredPermissions = ["Deny"],
            Navigation = [new(deniedBranch)]
        });
        registry.AddPage<UnconfiguredPage>(new()
        {
            Title = UIRegistryText.Localized<DeniedResource>("Page:Title"),
            Description = UIRegistryText.Localized<DeniedResource>("Page:Description"),
            RequiredPermissions = ["Missing"],
            Navigation = [new(deniedBranch)]
        });
        registry.Seal();
        await using var services = new ServiceCollection()
            .AddSingleton(TestPagePermissions.Create((permission, _) => Task.FromResult(permission == "Allow")))
            .BuildServiceProvider();
        var localization = new TestLocalizationCatalog();
        var search = CreateSearch(registry, services, localization);

        var entries = await search.CreateEntriesAsync(TestContext.Current.CancellationToken);

        entries.Select(static entry => entry.Item.Href).Should().BeEquivalentTo("/search/public", "/permitted");
        entries.Should().OnlyContain(entry => entry.CategoryBreadcrumb == "Operations");
        localization.RequestedResourceTypes.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateEntriesAsync_WhenPageHasOnlyParameterizedRoutes_ShouldSkipAccessAndLocalization()
    {
        var registry = TestPagePermissions.Registry(["Counting"], typeof(TemplateResource));
        ConsoleCategories.Register(registry);
        var category = registry.RegisterCategory("package.records", "Records", description: "Inspect stored records.");
        registry.AddPage<RecordsPage>(new()
        {
            Title = UIRegistryText.Literal("Record list"),
            Navigation = [new(category)]
        });
        registry.AddPage<ParameterizedPage>(new()
        {
            Title = UIRegistryText.Localized<TemplateResource>("Page:Title"),
            Description = UIRegistryText.Localized<TemplateResource>("Page:Description"),
            RequiredPermissions = ["Counting"]
        });
        registry.Seal();
        Assert.True(registry.TryGetRegisteredPage(typeof(ParameterizedPage), out var page));
        page.RouteTemplates.Should().BeEquivalentTo("items/{id}", "items/{id:int}", "files/{*path}", "reports/{year?}");
        var evaluations = 0;
        var policy = TestPagePermissions.Create((_, _) => { evaluations++; return Task.FromResult(true); });
        await using var services = new ServiceCollection().AddSingleton(policy).BuildServiceProvider();
        var localization = new TestLocalizationCatalog();
        var search = CreateSearch(registry, services, localization);

        var entries = await search.CreateEntriesAsync(TestContext.Current.CancellationToken);

        entries.Should().ContainSingle().Which.Item.Href.Should().Be("/records");
        evaluations.Should().Be(0);
        localization.RequestedResourceTypes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Operations", "Diagnostics", "Memory", "Heap snapshot", "Inspect managed memory.")]
    [InlineData("运行", "诊断", "内存", "堆快照", "检查托管内存。")]
    public async Task CreateEntriesAsync_WhenCategoriesAreNested_ShouldResolveBreadcrumbsFromTheirOwningResources(
        string rootTitle,
        string branchTitle,
        string leafTitle,
        string pageTitle,
        string pageDescription)
    {
        var registry = TestPagePermissions.Registry(null, typeof(RootResource), typeof(BranchResource), typeof(PageResource));
        ConsoleCategories.Register(registry);
        var root = registry.RegisterLocalizedCategory<RootResource>("package.operations", "Root:Title");
        var branch = registry.RegisterLocalizedCategory<BranchResource>(
            "package.diagnostics", "Branch:Title", parentId: root);
        var leaf = registry.RegisterLocalizedCategory<BranchResource>(
            "package.memory", "Leaf:Title", parentId: branch);
        registry.AddPage<HeapPage>(new()
        {
            Title = UIRegistryText.Localized<PageResource>("Page:Title"),
            Description = UIRegistryText.Localized<PageResource>("Page:Description"),
            Navigation = [new(leaf)]
        });
        registry.Seal();
        using var services = new ServiceCollection().BuildServiceProvider();
        var localization = new TestLocalizationCatalog(new Dictionary<Type, IStringLocalizer>
        {
            [typeof(RootResource)] = new TranslationLocalizer(new Dictionary<string, string>
            {
                ["Root:Title"] = rootTitle
            }),
            [typeof(BranchResource)] = new TranslationLocalizer(new Dictionary<string, string>
            {
                ["Branch:Title"] = branchTitle,
                ["Leaf:Title"] = leafTitle
            }),
            [typeof(PageResource)] = new TranslationLocalizer(new Dictionary<string, string>
            {
                ["Page:Title"] = pageTitle,
                ["Page:Description"] = pageDescription
            })
        });
        var fallback = new FallbackLocalizer();
        var search = CreateSearch(registry, services, localization, fallback);

        var entry = (await search.CreateEntriesAsync(TestContext.Current.CancellationToken))
            .Should().ContainSingle().Subject;

        entry.Title.Should().Be(pageTitle);
        entry.Description.Should().Be(pageDescription);
        entry.CategoryBreadcrumb.Should().Be($"{rootTitle} / {branchTitle} / {leafTitle}");
        entry.RootCategory.Should().Be(rootTitle);
        entry.RootCategoryId.Should().Be(root);
        entry.Item.Should().BeSameAs(registry.GetNavItems().Single());
        localization.RequestedResourceTypes.Should().BeEquivalentTo(
            new[] { typeof(RootResource), typeof(BranchResource), typeof(PageResource) });
        fallback.Evaluations.Should().Be(0);
    }

    [Theory]
    [InlineData("Link purpose", "Page purpose", "Branch capabilities", "Root capabilities", "Link purpose", 0)]
    [InlineData(null, "Page purpose", "Branch capabilities", "Root capabilities", "Page purpose", 0)]
    [InlineData(null, null, "Branch capabilities", "Root capabilities", "Branch capabilities", 0)]
    [InlineData(null, null, null, "Root capabilities", "Root capabilities", 0)]
    [InlineData(null, null, null, null, "Open Destination via Root / Branch.", 1)]
    public async Task CreateEntriesAsync_WhenDescriptionsAreOptional_ShouldUseTheMostSpecificDescription(
        string? navigationDescription,
        string? pageDescription,
        string? branchDescription,
        string? rootDescription,
        string expectedDescription,
        int fallbackEvaluations)
    {
        var registry = TestPagePermissions.Registry();
        ConsoleCategories.Register(registry);
        var root = registry.RegisterCategory("package.root", "Root", description: rootDescription);
        var branch = registry.RegisterCategory(
            "package.branch", "Branch", parentId: root, description: branchDescription);
        registry.AddPage<DestinationPage>(new()
        {
            Title = UIRegistryText.Literal("Destination"),
            Description = pageDescription is null ? null : UIRegistryText.Literal(pageDescription),
            Navigation =
            [
                new(branch) { Description = navigationDescription is null ? null : UIRegistryText.Literal(navigationDescription) }
            ]
        });
        registry.Seal();
        using var services = new ServiceCollection().BuildServiceProvider();
        var fallback = new FallbackLocalizer();
        var search = CreateSearch(registry, services, new TestLocalizationCatalog(), fallback);

        var entry = (await search.CreateEntriesAsync(TestContext.Current.CancellationToken))
            .Should().ContainSingle().Subject;

        entry.Description.Should().Be(expectedDescription);
        fallback.Evaluations.Should().Be(fallbackEvaluations);
    }

    private static NavigationSearchCatalog CreateSearch(
        PageRegistry registry,
        IServiceProvider services,
        ILocalizationCatalog localization,
        FallbackLocalizer? fallback = null)
    {
        return new NavigationSearchCatalog(
            registry,
            TestPagePermissions.Evaluator(registry, services.GetService<global::Monica.Core.Authorization.IPermissionAuthorizer>() ?? TestPagePermissions.Create(false)),
            localization,
            fallback ?? new FallbackLocalizer());
    }

    [Route("/search/public")]
    [Route("/search/unlisted")]
    private sealed class PublicPage : ComponentBase;

    [Route("/permitted")]
    private sealed class PermittedPage : ComponentBase;

    [Route("/search/denied")]
    private sealed class DeniedPage : ComponentBase;

    [Route("/missing-policy")]
    private sealed class UnconfiguredPage : ComponentBase;

    [Route("/records")]
    private sealed class RecordsPage : ComponentBase;

    [Route("/items/{id}")]
    [Route("/items/{id:int}")]
    [Route("/files/{*path}")]
    [Route("/reports/{year?}")]
    private sealed class ParameterizedPage : ComponentBase;

    [Route("/heap")]
    private sealed class HeapPage : ComponentBase;

    [Route("/destination")]
    private sealed class DestinationPage : ComponentBase;

    private sealed class DeniedResource : ILocalizationResource;

    private sealed class TemplateResource : ILocalizationResource;

    private sealed class RootResource : ILocalizationResource;

    private sealed class BranchResource : ILocalizationResource;

    private sealed class PageResource : ILocalizationResource;

    private sealed class TestLocalizationCatalog(IReadOnlyDictionary<Type, IStringLocalizer>? resources = null)
        : ILocalizationCatalog
    {
        public HashSet<Type> RequestedResourceTypes { get; } = [];

        public bool IsRegistered(Type resourceType) => resources?.ContainsKey(resourceType) == true;

        public IStringLocalizer For<TResource>() where TResource : class, ILocalizationResource => For(typeof(TResource));

        public IStringLocalizer For(Type resourceType)
        {
            RequestedResourceTypes.Add(resourceType);
            return resources is not null && resources.TryGetValue(resourceType, out var localizer)
                ? localizer
                : throw new InvalidOperationException($"Unexpected localization lookup: {resourceType.Name}.");
        }

        public string Get<TResource>(string key) where TResource : class, ILocalizationResource => For<TResource>()[key].Value;

        public string Get<TResource>(string key, params object[] arguments) where TResource : class, ILocalizationResource
            => For<TResource>()[key, arguments].Value;
    }

    private sealed class TranslationLocalizer(IReadOnlyDictionary<string, string> translations)
        : EchoStringLocalizer<PageResource>
    {
        public override LocalizedString this[string name] => translations.TryGetValue(name, out var value)
            ? new LocalizedString(name, value, resourceNotFound: false)
            : base[name];
    }

    private sealed class FallbackLocalizer : EchoStringLocalizer<NavigationSearchResource>
    {
        public int Evaluations { get; private set; }

        public override LocalizedString this[string name, params object[] arguments]
        {
            get
            {
                Evaluations++;
                return new LocalizedString(
                    name,
                    string.Format(CultureInfo.InvariantCulture, "Open {0} via {1}.", arguments),
                    resourceNotFound: false);
            }
        }
    }
}
