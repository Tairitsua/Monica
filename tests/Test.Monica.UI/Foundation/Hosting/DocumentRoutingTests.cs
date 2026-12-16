using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Monica.UI.Hosting;
using Monica.UI.Pages;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.Hosting;

public sealed class DocumentRoutingTests
{
    [Theory]
    [InlineData("GET", "/releases/v2.1", "text/html", true)]
    [InlineData("GET", "/orders", "text/html;q=0, */*", false)]
    [InlineData("GET", "/orders", "application/json", false)]
    [InlineData("HEAD", "/orders", "text/html", false)]
    [InlineData("GET", "/backend/missing", "text/html", false)]
    [InlineData("GET", "/_content/missing", "text/html", false)]
    [InlineData("GET", "/swagger/demo/swagger.json", "text/html", false)]
    [InlineData("GET", "/assets/bundle.js", "text/html", false)]
    public void MissingDocuments_PreserveOtherHttpResponses(string method, string path, string accept, bool expected)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        http.Request.Path = path;
        http.Request.Headers.Accept = accept;
        var options = new global::Monica.Modules.ModuleUIHostOption();
        options.ExcludeFromNotFoundPage("/backend");

        Assert.Equal(expected, DocumentNotFound.IsNavigation(http, null, options.NotFoundExclusions));
        Assert.False(DocumentNotFound.IsNavigation(http, 5467, options.NotFoundExclusions));
        http.Request.Headers["Sec-Fetch-Dest"] = "script";
        Assert.False(DocumentNotFound.IsNavigation(http, null, options.NotFoundExclusions));
        http.Request.Headers["Sec-Fetch-Dest"] = "document";
        http.SetEndpoint(new Endpoint(null, EndpointMetadataCollection.Empty, "API"));
        Assert.False(DocumentNotFound.IsNavigation(http, null, options.NotFoundExclusions));
    }

    [Fact]
    public async Task DynamicHome_CannotReplaceAnApplicationRoot()
    {
        var root = RoutePatternFactory.Parse("/");
        var endpoints = new DocumentEndpoints(new DefaultEndpointDataSource(
            new RouteEndpoint(_ => Task.CompletedTask, root, 0,
                new EndpointMetadataCollection(new ComponentTypeMetadata(typeof(ErrorPage))), "Orders"),
            new RouteEndpoint(_ => Task.CompletedTask, root, 0,
                new EndpointMetadataCollection(new ShellRouteRedirect(null)), "Shell")));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => endpoints.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Orders", error.Message);
        Assert.Contains("Shell", error.Message);
    }
}
