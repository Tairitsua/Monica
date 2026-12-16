using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Annotations;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Configuration.UI.Components;
using Monica.Configuration.UI.Pages;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using NSubstitute;
using Test.Monica.Configuration.UI.Infrastructure;
using Xunit;
using TestContext = Xunit.TestContext;

namespace Test.Monica.Configuration.UI.Pages;

public sealed class ConfigurationStatePageNavigationTests
{
    private const string STARTUP_KEY = "catalog.startup";
    private const string INITIAL_KEY = "catalog.initial";
    private const string FIRST_KEY = "catalog.first";
    private const string SECOND_KEY = "catalog.second";
    private const string FAULT_KEY = "catalog.fault";
    private const string ROUTE = "/configuration/state?review=docked&definitionKey=";

    [Fact]
    public async Task Navigation_WhenDefinitionAndPathChange_ShouldKeepCatalogAndReviewAndReadOnlyTheNewDefinition()
    {
        var fixture = new ReadFixture();
        await using var app = await fixture.CreateApplicationAsync();
        await using var scope = app.CreateScope(TestContext.Current.CancellationToken);
        await using var context = CreateContext(scope.Resolve<ConfigurationFacade>());
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(ROUTE + INITIAL_KEY);
        var cut = context.Render<ConfigurationStatePage>();
        cut.WaitForAssertion(() => AssertLoaded(cut, INITIAL_KEY));
        var catalog = cut.FindComponent<ConfigurationDefinitionList>().Instance;
        var dock = cut.FindComponent<ConfigurationDockedReview>().Instance;

        fixture.ClearCalls();
        await cut.InvokeAsync(() => navigation.NavigateTo(ROUTE + SECOND_KEY));
        cut.WaitForAssertion(() => AssertLoaded(cut, SECOND_KEY));
        Assert.Same(catalog, cut.FindComponent<ConfigurationDefinitionList>().Instance);
        Assert.Same(dock, cut.FindComponent<ConfigurationDockedReview>().Instance);
        await fixture.Store.DidNotReceive().ListPublishedDefinitionEntriesAsync(Arg.Any<CancellationToken>());
        await fixture.Store.Received().GetManyAsync(Arg.Is<IReadOnlyList<string>>(keys => keys.Count == 1 && keys[0] == SECOND_KEY), Arg.Any<CancellationToken>());
        await fixture.Store.DidNotReceive().GetManyAsync(Arg.Is<IReadOnlyList<string>>(keys => keys.Contains(INITIAL_KEY)), Arg.Any<CancellationToken>());

        fixture.ClearCalls();
        await cut.InvokeAsync(() => navigation.NavigateTo(ROUTE + SECOND_KEY + "&path=Nested.Label"));
        cut.WaitForAssertion(() =>
        {
            var row = Assert.Single(cut.FindComponents<ConfigurationValueRow>(), r =>
                r.Instance.Node.RelativePath.Equals(LogicalPath.FromProperties("Nested", "Label")));
            Assert.Equal(LogicalPath.FromProperties("Nested", "Label"), row.Instance.HighlightedPath);
        });
        Assert.Same(catalog, cut.FindComponent<ConfigurationDefinitionList>().Instance);
        Assert.Same(dock, cut.FindComponent<ConfigurationDockedReview>().Instance);
        Assert.Empty(fixture.Store.ReceivedCalls().Select(call => call.GetMethodInfo().Name));

        await cut.InvokeAsync(() => navigation.NavigateTo(ROUTE + FAULT_KEY));
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(FAULT_KEY, catalog.SelectedDefinition?.DefinitionKey);
            Assert.False(catalog.SelectedDefinition!.CanManage);
            Assert.Empty(cut.FindComponents<ConfigurationValueRow>());
        });
        await cut.InvokeAsync(() => navigation.NavigateTo(ROUTE + "missing"));
        cut.WaitForAssertion(() => Assert.Null(catalog.SelectedDefinition));
        Assert.Same(catalog, cut.FindComponent<ConfigurationDefinitionList>().Instance);
        Assert.Same(dock, cut.FindComponent<ConfigurationDockedReview>().Instance);
        Assert.Empty(fixture.Store.ReceivedCalls());
    }

    [Fact]
    public async Task Navigation_WhenOlderDefinitionReadCompletesLast_ShouldKeepTheNewestSelection()
    {
        var fixture = new ReadFixture();
        await using var app = await fixture.CreateApplicationAsync();
        await using var scope = app.CreateScope(TestContext.Current.CancellationToken);
        await using var context = CreateContext(scope.Resolve<ConfigurationFacade>());
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(ROUTE + INITIAL_KEY);
        var cut = context.Render<ConfigurationStatePage>();
        cut.WaitForAssertion(() => AssertLoaded(cut, INITIAL_KEY));
        var catalog = cut.FindComponent<ConfigurationDefinitionList>().Instance;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<ConfigurationEffectiveValueDocument?>>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Store.GetManyAsync(Arg.Is<IReadOnlyList<string>>(keys => keys.Contains(FIRST_KEY)), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            started.TrySetResult();
            return release.Task;
        });

        try
        {
            await cut.InvokeAsync(() => navigation.NavigateTo(ROUTE + FIRST_KEY));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            cut.WaitForAssertion(() =>
            {
                Assert.Equal(FIRST_KEY, catalog.SelectedDefinition?.DefinitionKey);
                Assert.Empty(cut.FindComponents<ConfigurationValueRow>());
                Assert.Same(catalog, cut.FindComponent<ConfigurationDefinitionList>().Instance);
            });
            await cut.InvokeAsync(() => navigation.NavigateTo(ROUTE + SECOND_KEY + "&path=Nested.Label"));
            cut.WaitForAssertion(() => AssertLoaded(cut, SECOND_KEY));
            var renders = cut.RenderCount;
            release.SetResult([ReadFixture.Document(FIRST_KEY)]);
            cut.WaitForAssertion(() =>
            {
                Assert.True(cut.RenderCount > renders);
                AssertLoaded(cut, SECOND_KEY);
                Assert.Same(catalog, cut.FindComponent<ConfigurationDefinitionList>().Instance);
                Assert.Equal(LogicalPath.FromProperties("Nested", "Label"),
                    Assert.Single(cut.FindComponents<ConfigurationValueRow>(), r =>
                        r.Instance.Node.RelativePath.Equals(LogicalPath.FromProperties("Nested", "Label"))).Instance.HighlightedPath);
            });
        }
        finally
        {
            release.TrySetResult([ReadFixture.Document(FIRST_KEY)]);
        }
    }

    private static void AssertLoaded(IRenderedComponent<ConfigurationStatePage> cut, string key)
    {
        var list = cut.FindComponent<ConfigurationDefinitionList>().Instance;
        Assert.Equal(key, list.SelectedDefinition?.DefinitionKey);
        Assert.NotEmpty(cut.FindComponents<ConfigurationValueRow>());
        Assert.All(cut.FindComponents<ConfigurationValueRow>(), row =>
        {
            Assert.Equal(key, row.Instance.Definition.DefinitionKey);
            Assert.Equal(ConfigurationMutationTargetKind.MonicaEffectiveStore, row.Instance.DefinitionState.WriteTargetKind);
        });
        Assert.False(cut.FindComponent<ConfigurationPageHeader>().Instance.Refreshing);
    }

    private static ConfigurationUiTestContext CreateContext(ConfigurationFacade facade)
    {
        var context = new ConfigurationUiTestContext(facade, configureServices: services =>
        {
            services.AddSingleton<ConfigurationStateStore>();
            services.AddSingleton<ConfigurationJsonDraftService>();
            services.AddSingleton<ConfigurationParameterPackageService>();
        });
        context.SetRendererInfo(new RendererInfo("Server", true));
        context.JSInterop.SetupModule("./_content/Monica.Configuration.UI/js/configuration-ui.js").Mode = JSRuntimeMode.Loose;
        return context;
    }

    private sealed class ReadFixture
    {
        internal IConfigurationStore Store { get; } = Substitute.For<IConfigurationStore>();

        internal async Task<MonicaTestApplication> CreateApplicationAsync()
        {
            Store.Descriptor.Returns(new ConfigurationStoreDescriptor { StoreKey = "catalog-test", DisplayName = "Catalog test store" });
            Store.ListPublishedDefinitionEntriesAsync(Arg.Any<CancellationToken>())
                .Returns([Published(INITIAL_KEY), Published(FIRST_KEY), Published(SECOND_KEY), Published(FAULT_KEY, fault: true)]);
            Store.GetManyAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
                .Returns(call => (IReadOnlyList<ConfigurationEffectiveValueDocument?>)call.Arg<IReadOnlyList<string>>().Select(Document).ToArray());
            var application = await new ScenarioFactory().CreateAsync(seams => seams.With<IConfigurationStore>(Store),
                TestContext.Current.CancellationToken);
            ClearCalls();
            return application;
        }

        internal void ClearCalls() => Store.ClearReceivedCalls();

        internal static ConfigurationEffectiveValueDocument Document(string key) => new()
        {
            DefinitionKey = key, SchemaVersion = 1, Version = 1, Json = "{\"Nested\":{\"Label\":\"current\"}}"
        };

        private static ConfigurationPublishedDefinitionEntry Published(string key, bool fault = false)
        {
            var definition = new ConfigurationDefinition
            {
                DefinitionKey = key, DisplayName = key, SectionPath = key, FromProject = "Test.Catalog",
                ClrTypeName = "Test.Catalog.Options", SchemaHash = "", ReloadBehavior = ConfigurationReloadBehavior.OnlineReloadable,
                Root = new()
                {
                    Name = "Root", NodeKey = "", RelativePath = LogicalPath.Root, ClrTypeName = "Test.Catalog.Options",
                    NodeKind = ConfigurationNodeKind.Object,
                    Children = [new ConfigurationNodeDefinition
                    {
                        Name = "Nested", NodeKey = "Nested", RelativePath = LogicalPath.FromProperties("Nested"),
                        ClrTypeName = "Test.Catalog.Nested", NodeKind = ConfigurationNodeKind.Object,
                        Children = [new ConfigurationNodeDefinition
                        {
                            Name = "Label", NodeKey = "Nested.Label", RelativePath = LogicalPath.FromProperties("Nested", "Label"),
                            ClrTypeName = "System.String", NodeKind = ConfigurationNodeKind.Scalar, ValueKind = ConfigurationValueKind.String
                        }]
                    }]
                }
            };
            definition = definition with
            {
                SchemaHash = ConfigurationDefinitionSchemaCodec.ComputeSchemaHash(definition.DefinitionKey, definition.SectionPath, definition.Root)
            };
            var entry = ConfigurationPublishedDefinitionEntry.Materialize(new()
            {
                StoreKey = "catalog-test", DefinitionKey = key, SectionPath = key, DisplayName = key,
                FromProject = definition.FromProject, ClrTypeName = definition.ClrTypeName,
                SchemaHash = definition.SchemaHash, SchemaVersion = 1, DefinitionRevision = 1,
                ReloadBehavior = fault ? "invalid" : definition.ReloadBehavior.ToString(),
                SchemaJson = ConfigurationDefinitionSchemaCodec.SerializeSchema(definition)
            });
            Assert.Equal(!fault, entry.IsAvailable);
            return entry;
        }
    }

    private sealed class ScenarioFactory : MonicaTestApplicationFactory<ConfigurationStatePageNavigationTests>
    {
        protected override Func<Type, bool>? FilterDiscoveredType => type => type == typeof(StartupFixture);
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(ConfigurationPermissions.Group).AllowAnonymous());
            builder.AddConfiguration();
        }
    }

    [Configuration("CatalogStartupFixture", DefinitionKey = STARTUP_KEY, Kind = ConfigurationKind.Startup)]
    public sealed class StartupFixture
    {
        public string Label { get; set; } = "initial";
    }
}
