using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.UI.Shared;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Support;

public sealed class JobSchedulerUiUrlsTests
{
    [Theory]
    [InlineData("https://example.test/")]
    [InlineData("https://example.test/lab/")]
    public void DetailRoundTripPreservesTheMountedCatalogAndItsQuery(string baseUri)
    {
        var navigation = new MountedNavigation(baseUri, "jobs/catalog?owner=a%2Bb#results");
        var detail = navigation.ToAbsoluteUri(JobSchedulerUiUrls.JobDefinition(new JobId("a+b", "report now"), navigation));
        var target = QueryHelpers.ParseQuery(detail.Query)["return"];

        Assert.Equal("jobs/catalog", JobSchedulerUiUrls.CurrentPath(navigation));
        Assert.Equal(baseUri + "jobs/catalog/a%2Bb/report%20now", detail.GetLeftPart(UriPartial.Path));
        Assert.Equal(navigation.Uri, navigation.ToAbsoluteUri(JobSchedulerUiUrls.ReturnLink(navigation, target)).AbsoluteUri);
    }

    [Theory]
    [InlineData("/jobs-external")]
    [InlineData("/jobs/../../other")]
    [InlineData("//other.test/")]
    [InlineData(null)]
    public void UnrelatedReturnTargetsFallBackToTheMountedCatalog(string? target)
    {
        var navigation = new MountedNavigation("https://example.test/lab/", "jobs/catalog/a/b");
        var url = navigation.ToAbsoluteUri(JobSchedulerUiUrls.ReturnLink(navigation, target));

        Assert.Equal("https://example.test/lab/jobs/catalog", url.AbsoluteUri);
    }

    private sealed class MountedNavigation : NavigationManager
    {
        public MountedNavigation(string baseUri, string relative) => Initialize(baseUri, baseUri + relative);
    }
}
