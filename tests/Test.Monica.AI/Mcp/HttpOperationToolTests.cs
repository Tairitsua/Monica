using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Monica.ApplicationModel.Models;
using Monica.Core.Execution;
using Monica.Core.XmlDocumentation.Abstractions;
using Monica.AI.Skills.Internal;
using NSubstitute;

namespace Test.Monica.AI.Mcp;

public sealed class HttpOperationToolTests
{
    public sealed record Filter(string[] Tags, int? Page);

    public interface IQueries
    {
        Task<Filter> FindAsync(int id, string term, Filter filter, CancellationToken ct);
    }

    [Fact]
    public async Task InvokeAsync_ShouldUseGeneratedBindingsAndPreserveAJsonFailureWithoutRetry()
    {
        var ct = TestContext.Current.CancellationToken;
        var method = typeof(IQueries).GetMethod(nameof(IQueries.FindAsync))!;
        var binding = new OperationHttpBinding("GET", "orders/{id:int}", "test", default,
            [OperationParameterSource.Route, OperationParameterSource.Query, OperationParameterSource.QueryObject]);
        var definition = new ApplicationOperationDefinition("Sales.Query.Find", "Sales", "Orders", method.Name,
            OperationIntent.Query, default, method, binding, null);
        var tool = new HttpOperationTool(definition, "sales_query_find", "sales",
            JsonSerializerOptions.Web, Substitute.For<IXmlDocumentationService>());
        tool.JsonSchema.GetProperty("properties").EnumerateObject().Select(f => f.Name)
            .Should().BeEquivalentTo("id", "term", "filter");
        var handler = new CaptureHandler();
        var services = new ServiceCollection();
        services.AddHttpClient("sales", client => client.BaseAddress = new Uri("https://example.invalid/root/"))
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        await using var provider = services.BuildServiceProvider();
        var arguments = new AIFunctionArguments
        {
            Services = provider, ["id"] = 42, ["term"] = "a&b",
            ["filter"] = new Filter(["new items", "a/b"], null)
        };
        var failure = await Assert.ThrowsAsync<OperationHttpFailure>(() => tool.InvokeAsync(arguments, ct).AsTask());
        failure.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        failure.Payload.GetProperty("reason").GetString().Should().Be("denied");
        handler.Requests.Should().ContainSingle().Which.Should()
            .Be("https://example.invalid/root/orders/42?term=a%26b&tags=new%20items&tags=a%2Fb");
        arguments["id"] = "../escape";
        await Assert.ThrowsAsync<ArgumentException>(() => tool.InvokeAsync(arguments, ct).AsTask());
        handler.Requests.Should().ContainSingle();
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = JsonContent.Create(new { reason = "denied" })
            });
        }
    }
}
