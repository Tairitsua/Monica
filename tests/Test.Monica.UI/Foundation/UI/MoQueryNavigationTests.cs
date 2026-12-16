using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Monica.UI.Shared.Services;
using Xunit;

namespace Test.Monica.UI;

public sealed class MoQueryNavigationTests
{
    [Fact]
    public void Set_BeforeTheFirstLocationIsApplied_ShouldComposeChangesAndApplyOnlyTheLatest()
    {
        var navigation = new PendingNavigation();
        var query = new MoQueryNavigation(navigation);
        query.Set(new Dictionary<string, object?> { ["q"] = "订单:A+B", ["page"] = null }, replace: true);
        query.Set(new Dictionary<string, object?> { ["sort"] = "name" });
        query.Set(new Dictionary<string, object?> { ["sort"] = "name" });

        Assert.Equal(2, navigation.Requests.Count);
        var first = navigation.Requests[0];
        var last = navigation.Requests[1];
        Assert.True(first.Replace);
        Assert.False(last.Replace);
        var destination = new Uri(last.Uri);
        var fields = QueryHelpers.ParseQuery(destination.Query);
        Assert.Equal("/lab/catalog", destination.AbsolutePath);
        Assert.Equal("#rows", destination.Fragment);
        Assert.Equal("订单:A+B", fields["q"].ToString());
        Assert.Equal("name", fields["sort"].ToString());
        Assert.False(fields.ContainsKey("page"));

        Assert.False(query.Observe(navigation.Apply(first.Uri)));
        Assert.Equal(last.Uri, query.Target);
        Assert.True(query.Observe(navigation.Apply(last.Uri)));
        Assert.Equal(last.Uri, query.Target);
        Assert.True(query.Observe(navigation.Apply(first.Uri)));
        Assert.Equal(first.Uri, query.Target);
    }

    [Fact]
    public void Observe_WhenTheBrowserSkipsAnEntryOrGoesBack_ShouldDropSupersededTargets()
    {
        var navigation = new PendingNavigation();
        var query = new MoQueryNavigation(navigation);
        query.NavigateTo("catalog?owner=A");
        query.NavigateTo("catalog?owner=B");
        Assert.True(query.Observe(navigation.Apply(navigation.Requests[^1].Uri)));

        query.NavigateTo("catalog?owner=C");
        var previous = navigation.Apply(navigation.Requests[0].Uri);
        Assert.True(query.Observe(previous));
        query.Set(new Dictionary<string, object?> { ["type"] = "all" });
        Assert.Equal("https://example.test/lab/catalog?owner=A&type=all", query.Target);
    }

    private sealed class PendingNavigation : NavigationManager
    {
        internal PendingNavigation()
            => Initialize("https://example.test/lab/", "https://example.test/lab/catalog?page=2#rows");

        internal List<(string Uri, bool Replace)> Requests { get; } = [];

        protected override void NavigateToCore(string uri, NavigationOptions options)
            => Requests.Add((uri, options.ReplaceHistoryEntry));

        internal string Apply(string location) => Uri = location;
    }
}
