using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Monica.AI.Mcp.Facades;
using Monica.Modules;
using Monica.AI.Skills;
using Xunit;

namespace Test.Monica.Reference.Api.Composition;

public sealed class ToolPublicationTests
{
    [Fact]
    public async Task PublicBindings_ShouldExecuteThroughTheRealReceiverAndKeepEndpointsIsolated()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new ReferenceApiTestApplicationFactory { PublishTools = true };
        await using var app = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var facade = scope.Resolve<McpFacade>();
        var manifest = (await facade.GetToolManifestAsync("orders", ct)).Data!;
        var reports = (await facade.GetToolManifestAsync("reports", ct)).Data!;
        var read = Assert.Single(manifest.Entries, e => e.Method == "GetRecentOrdersAsync");
        var create = Assert.Single(manifest.Entries, e => e.Method == "CreateOrderAsync");
        Assert.Equal(ToolDisposition.Published, read.Disposition);
        Assert.Equal(ToolDisposition.Published, create.Disposition);
        Assert.True(read.ReadOnly);
        Assert.False(create.ReadOnly);
        Assert.DoesNotContain("cancellationToken", read.InputSchema!.Value.GetRawText());
        Assert.Contains("request", create.InputSchema!.Value.GetRawText());
        Assert.Contains(manifest.Entries, e => e.Method == "GetOrderLimitAsync" &&
            e.Disposition == ToolDisposition.NoPublicBinding);
        Assert.Contains(manifest.Entries, e => e.Permission == ConfigurationPermissions.ViewSensitive &&
            e.Disposition == ToolDisposition.ExcludedByTrait);
        Assert.Contains(reports.Entries, e => e.Id == "Ordering.Query.GetOrders" &&
            e.Disposition == ToolDisposition.Excluded);
        Assert.Contains(reports.CompareTo(manifest), change => change.Id == create.Id && change.Before is null);
        Assert.Empty(manifest.CompareTo(JsonSerializer.Deserialize<ToolManifest>(JsonSerializer.Serialize(manifest))!));

        using var http = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        await using var orders = await ConnectAsync(http, "orders", ct);
        await using var queries = await ConnectAsync(http, "reports", ct);
        var list = await orders.ListToolsAsync(cancellationToken: ct);
        Assert.Contains(list, tool => tool.Name == "configuration_get_definitions");
        Assert.Contains(list, tool => tool.Name == "jobs_query_executions");
        Assert.DoesNotContain(list, tool => tool.Name == "jobs_cancel_execution");
        Assert.NotNull(Assert.Single(list, tool => tool.Name == create.Name).ProtocolTool.OutputSchema);
        var definitions = await orders.CallToolAsync("configuration_get_definitions", cancellationToken: ct);
        Assert.False(definitions.IsError is true);
        Assert.NotNull(definitions.StructuredContent);
        var payload = new Dictionary<string, object?>
        {
            ["request"] = new { orderNumber = "MCP-42", customerName = "Sample", total = 42m }
        };
        var invalid = await orders.CallToolAsync(create.Name,
            new Dictionary<string, object?> { ["request"] = new { orderNumber = "", customerName = "", total = -1m } },
            cancellationToken: ct);
        Assert.True(invalid.IsError);
        Assert.NotNull(invalid.StructuredContent);
        var created = await orders.CallToolAsync(create.Name, payload, cancellationToken: ct);
        Assert.False(created.IsError is true);
        Assert.Contains("MCP-42", created.StructuredContent!.Value.GetRawText());
        var recent = await queries.CallToolAsync(read.Name, cancellationToken: ct);
        Assert.Contains("MCP-42", recent.StructuredContent!.Value.GetRawText());
        var aliases = (await queries.ListToolsAsync(cancellationToken: ct)).Select(t => t.Name);
        Assert.DoesNotContain(create.Name, aliases);
        await Assert.ThrowsAsync<ModelContextProtocol.McpProtocolException>(async () =>
            await queries.CallToolAsync(create.Name, payload, cancellationToken: ct));
    }

    [Fact]
    public async Task ApplicationContracts_ShouldInvokeTheRealPipelineWithoutAnHttpClient()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new ReferenceApiTestApplicationFactory { PublishTools = true };
        await using var app = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var manifest = (await scope.Resolve<McpFacade>().GetToolManifestAsync("contracts", ct)).Data!;
        var create = Assert.Single(manifest.Entries, e => e.Method == "CreateOrderAsync");
        Assert.Equal(ToolDisposition.Published, create.Disposition);
        Assert.Null(create.Client);
        Assert.Null(create.Route);
        Assert.False(create.ReadOnly);
        Assert.DoesNotContain("cancellationToken", create.InputSchema!.Value.GetRawText());
        using var http = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        await using var client = await ConnectAsync(http, "contracts", ct);
        var protectedQuery = Assert.Single(manifest.Entries, e => e.Id == "Ordering.Query.GetOrderBacklog");
        var denied = await client.CallToolAsync(protectedQuery.Name, cancellationToken: ct);
        Assert.True(denied.IsError);
        var invalid = await client.CallToolAsync(create.Name, new Dictionary<string, object?>
        {
            ["request"] = new { orderNumber = "", customerName = "", total = -1m }
        }, cancellationToken: ct);
        Assert.True(invalid.IsError);
        var created = await client.CallToolAsync(create.Name, new Dictionary<string, object?>
        {
            ["request"] = new { orderNumber = "CONTRACT-1", customerName = "Sample", total = 11m }
        }, cancellationToken: ct);
        Assert.False(created.IsError is true, JsonSerializer.Serialize(created.Content));
        var query = Assert.Single(manifest.Entries, e => e.Id == "Ordering.Query.GetOrders");
        var list = await client.CallToolAsync(query.Name, cancellationToken: ct);
        Assert.Contains("CONTRACT-1", list.StructuredContent!.Value.GetRawText());
    }

    [Fact]
    public async Task ApplicationContracts_UseTheConfiguredRemoteRoleAndCredentials()
    {
        var ct = TestContext.Current.CancellationToken;
        using var reports = new ReferenceApiTestApplicationFactory { SplitAppId = "reports", AdmitPeer = true };
        await using var target = await reports.CreateAsync(cancellationToken: ct);
        using var orders = new ReferenceApiTestApplicationFactory
        {
            SplitAppId = "orders",
            Peer = (TestServer)target.Services.GetRequiredService<IServer>(),
            UseServiceCredential = true,
            PublishTools = true
        };
        await using var source = await orders.CreateAsync(cancellationToken: ct);
        using var http = ((TestServer)source.Services.GetRequiredService<IServer>()).CreateClient();
        await using var client = await ConnectAsync(http, "contracts", ct);
        var response = await client.CallToolAsync("ordering_query_get_order_backlog", cancellationToken: ct);
        Assert.False(response.IsError is true, JsonSerializer.Serialize(response.Content));
        var call = Assert.Single(orders.Calls);
        Assert.Equal("/_monica/internal/v1/Ordering.Query.GetOrderBacklog", call.Path);
        Assert.StartsWith("Bearer ", call.Authorization);
        Assert.Single(reports.Logs.Entries, entry => entry.Message.StartsWith("Read the reporting backlog"));
    }

    private static Task<McpClient> ConnectAsync(HttpClient http, string name, CancellationToken ct) =>
        McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, $"/mcp/{name}"),
            TransportMode = HttpTransportMode.StreamableHttp
        }, http), cancellationToken: ct);
}
