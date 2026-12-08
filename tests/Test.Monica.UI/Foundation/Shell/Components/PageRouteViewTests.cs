using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Testing.Localization;
using Monica.UI.Localization;
using Monica.UI.Pages;
using Monica.UI.Shell.Components;
using Monica.UI.Shell.Support;
using MudBlazor.Services;
using Test.Monica.UI.Shell.Components.Support;
using Xunit;

namespace Test.Monica.UI.Shell.Components;

public sealed class PageRouteViewTests
{
    [Fact]
    public void ProtectedRoute_WhenAuthorizationIsPendingOrDenied_ShouldNotInstantiatePage()
    {
        using var context = CreateContext(out var policy, out var tracker);
        var focus = context.JSInterop.SetupModule("./_content/Monica.UI/js/shell-page-focus.js")
            .Setup<bool>("focusDeniedHeading", _ => true).SetResult(false);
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

    private static BunitContext CreateContext(
        out ControllablePolicy policy,
        out RouteInstantiationTracker tracker,
        bool addToNav = false,
        bool addProductAssembly = false)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.Services.AddSingleton<IStringLocalizer<SharedResource>>(new EchoStringLocalizer<SharedResource>());

        policy = new ControllablePolicy();
        tracker = new RouteInstantiationTracker();
        var registry = new PageRegistry();
        registry.RegisterPage<ProtectedTestPage>(
            "protected",
            "Protected",
            accessPolicyType: typeof(ControllablePolicy));
        registry.RegisterPage<RegisteredTestPage>(RegisteredTestPage.ROUTE, "Registered module page", addToNav: addToNav);
        if (addProductAssembly)
        {
            registry.AddHostPageAssembly(typeof(UnregisteredTestPage).Assembly);
        }
        registry.Seal();

        context.Services.AddSingleton<IPageCatalog>(registry);
        context.Services.AddSingleton(policy);
        context.Services.AddSingleton(tracker);
        context.Services.AddScoped<PageAccessEvaluator>();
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

    private sealed class ControllablePolicy : IPageAccessPolicy
    {
        private readonly TaskCompletionSource<bool> _decision =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> IsAuthorizedAsync(CancellationToken cancellationToken = default) =>
            _decision.Task.WaitAsync(cancellationToken);

        public void Complete(bool isAuthorized) => _decision.TrySetResult(isAuthorized);
    }
}
