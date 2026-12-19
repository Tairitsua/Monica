using Monica.Core.Identity;
using Test.Monica.UI.Shell.Support;
using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.Testing.Localization;
using Monica.UI.Localization;
using Monica.UI.Pages;
using Monica.UI.Authorization;
using Monica.UI.Routing;
using Monica.UI.Shell.Support;
using Monica.UI.Shell.State;
using Monica.UI.Hosting;
using NSubstitute;
using Test.Monica.UI.Shell.Components.Support;
using Xunit;

namespace Test.Monica.UI.Shell.Components;

public sealed class PageRouteViewTests
{
    [Fact]
    public void ProtectedRoute_WhenAuthorizationIsPendingOrDenied_ShouldNotInstantiatePage()
    {
        using var context = CreateContext(out var policy, out var tracker);
        var focus = context.JSInterop.Setup<bool>("MoHost.focusDeniedHeading", _ => true).SetResult(false);
        var cut = RenderRoute<ProtectedTestPage>(context);

        cut.Markup.Should().Contain("RouteAccess:Checking");
        tracker.ProtectedPageInitializations.Should().Be(0);

        policy.Complete(false);

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("RouteAccess:DeniedTitle");
            cut.Find("a").GetAttribute("href").Should().Be(RegisteredTestPage.ROUTE);
            cut.Find("[role='status']").TextContent.Should().Be("RouteAccess:DeniedTitle");
            focus.Invocations.Should().ContainSingle();
        });
        tracker.ProtectedPageInitializations.Should().Be(0);
    }

    [Fact]
    public void ProtectedRoute_WhenAuthorizationAllows_ShouldInstantiatePageAfterDecision()
    {
        using var context = CreateContext(out var policy, out var tracker);
        var cut = RenderRoute<ProtectedTestPage>(context);
        tracker.ProtectedPageInitializations.Should().Be(0);

        policy.Complete(true);

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("protected-page"));
        tracker.ProtectedPageInitializations.Should().Be(1);
    }

    [Fact]
    public void NavigationChange_ShouldAllowRegisteredPageAndIgnoreStaleProtectedDecision()
    {
        using var context = CreateContext(out var policy, out var tracker);
        var cut = RenderRoute<ProtectedTestPage>(context);

        cut.Render(parameters => parameters
            .Add(component => component.RouteData, CreateRouteData<RegisteredTestPage>())
            .Add(component => component.DefaultLayout, typeof(TestLayout)));

        cut.WaitForAssertion(() => cut.Markup.Should().Contain(RegisteredTestPage.MARKER));
        policy.Complete(true);

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain(RegisteredTestPage.MARKER);
            tracker.ProtectedPageInitializations.Should().Be(0);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ModuleRoute_WhenComponentIsNotRegistered_ShouldRenderNotFoundWithoutInitializingPage(bool addToNav)
    {
        using var context = CreateContext(out _, out var tracker, addToNav);
        var cut = RenderRoute<RegisteredTestPage>(context);
        cut.Markup.Should().Contain(RegisteredTestPage.MARKER);
        tracker.RegisteredPageInitializations.Should().Be(1);

        cut.Render(parameters => parameters
            .Add(component => component.RouteData, CreateRouteData<UnregisteredTestPage>()));

        cut.FindComponents<NotFoundPage>().Should().ContainSingle();
        cut.FindComponents<UnregisteredTestPage>().Should().BeEmpty();
        cut.Markup.Should().Contain("PageNotFound:Title").And.NotContain("RouteAccess:DeniedTitle");
        tracker.UnregisteredPageInitializations.Should().Be(0);
    }

    [Fact]
    public void NavigationChange_WhenDestinationIsDisabled_ShouldIgnoreStaleProtectedDecision()
    {
        using var context = CreateContext(out var policy, out var tracker);
        var cut = RenderRoute<ProtectedTestPage>(context);

        cut.Render(parameters => parameters
            .Add(component => component.RouteData, CreateRouteData<UnregisteredTestPage>()));
        policy.Complete(true);

        cut.WaitForAssertion(() =>
        {
            cut.FindComponents<NotFoundPage>().Should().ContainSingle();
            tracker.ProtectedPageInitializations.Should().Be(0);
            tracker.UnregisteredPageInitializations.Should().Be(0);
        });
    }

    [Fact]
    public void ProductRoute_WhenAssemblyIsExplicitlyAdded_ShouldRenderWithoutPageRegistration()
    {
        using var context = CreateContext(out _, out var tracker, addProductAssembly: true);
        var cut = RenderRoute<UnregisteredTestPage>(context);

        cut.Markup.Should().Contain(UnregisteredTestPage.MARKER);
        tracker.UnregisteredPageInitializations.Should().Be(1);
    }

    [Fact]
    public void FocusMode_WhenNavigatingWithinSameModule_ShouldPersistOverrideAcrossRoutesAndIsolateOtherModules()
    {
        using var context = CreateContext(out var policy, out _, addProductAssembly: false, includeShellState: true);
        var shell = context.Services.GetRequiredService<ShellState>();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        context.JSInterop.Setup<bool>("MoHost.focusDeniedHeading", _ => true).SetResult(false);

        navigation.NavigateTo("/mod-a/primary");
        var cut = RenderRoute<ModuleAPrimaryPage>(context);
        shell.IsFocusMode.Should().BeFalse();

        shell.ToggleFocusMode();
        shell.IsFocusMode.Should().BeTrue();

        navigation.NavigateTo("/mod-a/secondary");
        cut.Render(parameters => parameters
            .Add(component => component.RouteData, CreateRouteData<ModuleASecondaryPage>())
            .Add(component => component.DefaultLayout, typeof(TestLayout)));
        shell.IsFocusMode.Should().BeTrue();

        navigation.NavigateTo("/mod-b/primary");
        cut.Render(parameters => parameters
            .Add(component => component.RouteData, CreateRouteData<ModuleBPrimaryPage>())
            .Add(component => component.DefaultLayout, typeof(TestLayout)));
        shell.IsFocusMode.Should().BeFalse();

        navigation.NavigateTo("/mod-a/primary");
        cut.Render(parameters => parameters
            .Add(component => component.RouteData, CreateRouteData<ModuleAPrimaryPage>())
            .Add(component => component.DefaultLayout, typeof(TestLayout)));
        shell.IsFocusMode.Should().BeTrue();

        navigation.NavigateTo("/mod-a/protected");
        cut.Render(parameters => parameters
            .Add(component => component.RouteData, CreateRouteData<ProtectedTestPage>())
            .Add(component => component.DefaultLayout, typeof(TestLayout)));
        policy.Complete(false);
        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("RouteAccess:DeniedTitle");
            shell.IsFocusMode.Should().BeFalse();
        });
        shell.ToggleFocusMode();
        shell.IsFocusMode.Should().BeFalse();

        navigation.NavigateTo("/mod-a/secondary");
        cut.Render(parameters => parameters
            .Add(component => component.RouteData, CreateRouteData<ModuleASecondaryPage>())
            .Add(component => component.DefaultLayout, typeof(TestLayout)));
        shell.IsFocusMode.Should().BeTrue();

        navigation.NavigateTo("/disabled-route");
        cut.Render(parameters => parameters
            .Add(component => component.RouteData, CreateRouteData<UnregisteredTestPage>())
            .Add(component => component.DefaultLayout, typeof(TestLayout)));
        shell.IsFocusMode.Should().BeFalse();
    }

    [Fact]
    public void FocusMode_WhenNavigatingParameterizedUnregisteredHostPage_ShouldPersistOverrideByComponentType()
    {
        using var context = CreateContext(out _, out _, addProductAssembly: true, includeShellState: true);
        var shell = context.Services.GetRequiredService<ShellState>();
        var navigation = context.Services.GetRequiredService<NavigationManager>();

        navigation.NavigateTo("/route-admission/unregistered/1");
        var cut = RenderRoute<UnregisteredTestPage>(context);
        shell.IsFocusMode.Should().BeFalse();

        shell.ToggleFocusMode();
        shell.IsFocusMode.Should().BeTrue();

        navigation.NavigateTo("/route-admission/unregistered/2");
        cut.Render(parameters => parameters
            .Add(component => component.RouteData, CreateRouteData<UnregisteredTestPage>())
            .Add(component => component.DefaultLayout, typeof(TestLayout)));
        shell.IsFocusMode.Should().BeTrue();
    }

    private static BunitContext CreateContext(
        out ControllablePolicy policy,
        out RouteInstantiationTracker tracker,
        bool addToNav = false,
        bool addProductAssembly = false,
        bool includeShellState = false)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IStringLocalizer<HostResource>>(new EchoStringLocalizer<HostResource>());

        policy = new ControllablePolicy();
        tracker = new RouteInstantiationTracker();
        var registry = TestPagePermissions.Registry(["Test.Protected"]);
        ConsoleCategories.Register(registry);
        var consoleOptions = new ModuleUIConsoleOption();
        ModuleAContributor.Register(consoleOptions, addToNav);
        ModuleBContributor.Register(consoleOptions);
        if (!addProductAssembly) consoleOptions.ApplyNavigation(registry, _ => true);
        if (addProductAssembly)
        {
            registry.AddHostPageAssembly(typeof(UnregisteredTestPage).Assembly);
        }
        registry.Seal();

        context.Services.AddSingleton<IPageCatalog>(registry);
        var control = policy;
        context.Services.AddSingleton(TestPagePermissions.Create((_, ct) => control.IsAuthorizedAsync(ct)));
        context.Services.AddSingleton(tracker);
        context.Services.AddCallerIdentity();
        context.Services.AddAuthorizationCore();
        context.Services.AddScoped<IPageAccess, PageAccessEvaluator>();
        context.Services.AddScoped<UIBrowserLifetime>();
        if (includeShellState)
        {
            context.Services.AddSingleton(new ShellState(Options.Create(new ModuleShellUIOption()), Substitute.For<IBrowserStorage>()));
            context.Services.AddCascadingValue(provider => new PagePresentation(provider.GetRequiredService<ShellState>().SyncRoute));
        }
        return context;
    }

    private static IRenderedComponent<PageRouteView> RenderRoute<TPage>(BunitContext context)
        where TPage : ComponentBase
    {
        return context.Render<PageRouteView>(parameters => parameters
            .Add(component => component.RouteData, CreateRouteData<TPage>())
            .Add(component => component.DefaultLayout, typeof(TestLayout)));
    }

    private static RouteData CreateRouteData<TPage>()
        where TPage : ComponentBase => new(typeof(TPage), new Dictionary<string, object?>());

    [Route("/mod-a/protected")]
    [RouteAccessReturn(RegisteredTestPage.ROUTE)]
    public sealed class ProtectedTestPage : ComponentBase
    {
        [Inject]
        public RouteInstantiationTracker Tracker { get; set; } = null!;

        protected override void OnInitialized()
        {
            Tracker.ProtectedPageInitializations++;
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.AddContent(0, "protected-page");
        }
    }

    public sealed class TestLayout : LayoutComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.AddContent(0, Body);
        }
    }

    private sealed class ControllablePolicy
    {
        private readonly TaskCompletionSource<bool> _decision =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> IsAuthorizedAsync(CancellationToken cancellationToken = default) =>
            _decision.Task.WaitAsync(cancellationToken);

        public void Complete(bool isAuthorized) => _decision.TrySetResult(isAuthorized);
    }

    [Route("/mod-a/primary")]
    public sealed class ModuleAPrimaryPage : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, "mod-a-primary");
    }

    [Route("/mod-a/secondary")]
    public sealed class ModuleASecondaryPage : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, "mod-a-secondary");
    }

    [Route("/mod-b/primary")]
    public sealed class ModuleBPrimaryPage : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, "mod-b-primary");
    }

    private sealed class ModuleAContributor
    {
        public static void Register(ModuleUIConsoleOption options, bool addToNav)
        {
            options.ConfigureNavigation(registry =>
            {
                registry.AddPage<ProtectedTestPage>(new()
                {
                    Title = UIRegistryText.Literal("Protected"),
                    RequiredPermissions = ["Test.Protected"]
                });
                registry.AddPage<RegisteredTestPage>(new()
                {
                    Title = UIRegistryText.Literal("Registered module page"),
                    Navigation = addToNav ? [new(BuiltInNavigationCategoryIds.Uncategorized)] : []
                });
                registry.AddPage<ModuleAPrimaryPage>(new()
                {
                    Title = UIRegistryText.Literal("Module A Primary"),
                    Navigation = [new(BuiltInNavigationCategoryIds.Uncategorized)]
                });
                registry.AddPage<ModuleASecondaryPage>(new() { Title = UIRegistryText.Literal("Module A Secondary") });
            }, focusScope: "mod-a");
        }
    }

    private sealed class ModuleBContributor
    {
        public static void Register(ModuleUIConsoleOption options)
        {
            options.ConfigureNavigation(static registry =>
                registry.AddPage<ModuleBPrimaryPage>(new()
                {
                    Title = UIRegistryText.Literal("Module B Primary"),
                    Navigation = [new(BuiltInNavigationCategoryIds.Uncategorized)]
                }),
                focusScope: "mod-b");
        }
    }
}
