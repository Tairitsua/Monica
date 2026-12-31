using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using Monica.Core.Localization.Abstractions;
using Monica.Modules;
using Monica.UI.Authorization;
using Monica.UI.Hosting;
using Monica.UI.Routing;
using NSubstitute;
using Xunit;

namespace Test.Monica.UI.Hosting;

public sealed class UIDestinationNavigatorTests
{
    [Fact]
    public async Task InPlaceSelection_WaitsForTheExactRecordAndCanReopenWithoutRouting()
    {
        var navigation = new Navigation();
        using var navigator = Create(navigation, PageAccessStatus.Allowed);
        var owner = new object();
        var selected = Record("same-prefix-1");
        var calls = 0;
        navigator.Publish(owner, Record(null), null, parameters =>
        {
            Assert.True(JsonElement.DeepEquals(selected.Parameters, parameters));
            calls++;
            return true;
        });

        for (var i = 0; i < 2; i++)
        {
            var pending = navigator.OpenAsync("records", selected.Parameters, TestContext.Current.CancellationToken);
            var detail = new object();
            navigator.Publish(detail, Record("same-prefix-2"), NavigationOutcome.Located);
            Assert.False(pending.IsCompleted);
            navigator.Publish(detail, selected, NavigationOutcome.Located);
            Assert.Equal(NavigationOutcome.Located, await pending);
            navigator.Clear(detail);
        }

        Assert.Equal(2, calls);
        Assert.Empty(navigation.Requests);
    }

    [Fact]
    public async Task InPlaceSelection_RechecksAccessAndParametersBeforeInvokingThePage()
    {
        var navigation = new Navigation();
        using var denied = Create(navigation, PageAccessStatus.Forbidden);
        using var allowed = Create(navigation, PageAccessStatus.Allowed);
        foreach (var navigator in new[] { denied, allowed })
            navigator.Publish(this, Record(null), null, _ => throw new InvalidOperationException("Unexpected selection."));

        Assert.Equal(NavigationOutcome.Denied, await denied.OpenAsync("records", Record("one").Parameters, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<JsonException>(() =>
            allowed.OpenAsync("records", JsonSerializer.SerializeToElement(new { undeclared = true }), TestContext.Current.CancellationToken));
        Assert.Empty(navigation.Requests);
    }

    [Fact]
    public async Task InPlaceSelection_ReplacingARequestCancelsItAndDecliningFallsBackToTheRoute()
    {
        var navigation = new Navigation();
        using var navigator = Create(navigation, PageAccessStatus.Allowed);
        navigator.Publish(this, Record(null), null, p => p.GetProperty("id").GetString() == "first");
        var first = navigator.OpenAsync("records", Record("first").Parameters, TestContext.Current.CancellationToken);
        var second = navigator.OpenAsync("records", Record("next").Parameters, TestContext.Current.CancellationToken);
        Assert.Equal(NavigationOutcome.Cancelled, await first);
        Assert.Equal("records?id=next", Assert.Single(navigation.Requests));
        navigator.Publish(this, Record("next"), NavigationOutcome.TargetMissing);
        Assert.Equal(NavigationOutcome.TargetMissing, await second);
    }

    private static UIPageContext Record(string? id) => UIPageContext.For("records", "Records", new { id });
    private sealed record Parameters(string? Id);

    private static UIDestinationNavigator Create(Navigation navigation, PageAccessStatus accessStatus)
    {
        var catalog = Substitute.For<IPageCatalog>();
        catalog.IsComponentEnabled(typeof(ComponentBase)).Returns(true);
        catalog.GetSurface(typeof(ComponentBase)).Returns(UISurface.Console);
        var access = Substitute.For<IPageAccess>();
        access.EvaluatePageAsync(typeof(ComponentBase), Arg.Any<CancellationToken>()).Returns(new PageAccessResult(accessStatus));
        var options = new ModuleUIHostOption();
        options.Destinations.Add("records", UIDestination.Create<ComponentBase, Parameters>("records", "Records",
            p => UIDestination.Query("records", ("id", p.Id)), p => p.Id));
        var result = new UIDestinationNavigator(navigation, catalog, access, Substitute.For<ILocalizationCatalog>(), Options.Create(options));
        result.PageReady(typeof(ComponentBase), PageAccessStatus.Allowed, UISurface.Console);
        return result;
    }

    private sealed class Navigation : NavigationManager
    {
        internal Navigation() => Initialize("https://example.test/", "https://example.test/records?filter=open");
        internal List<string> Requests { get; } = [];

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Requests.Add(uri);
            Uri = ToAbsoluteUri(uri).AbsoluteUri;
            NotifyLocationChanged(false);
        }
    }
}
