using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.DevOps.K8S.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.DevOps.K8S.Modules;

public sealed class ModuleK8STests
{
    private const string ROUTE = "/k8s/runtime-config";
    private const string STORED_PASSWORD = "fixture-secret";

    [Fact]
    public async Task GetRuntimeConfig_WhenConfigured_ShouldReturnOnlyPasswordPresence()
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new K8SApplicationFactory().CreateAsync(cancellationToken: token);
        using var client = ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

        using var response = await client.GetAsync(ROUTE, token);

        await AssertSnapshotAsync(response, "node-a", true, token);
    }

    [Theory]
    [InlineData(null, false, STORED_PASSWORD)]
    [InlineData(" ", false, STORED_PASSWORD)]
    [InlineData("replacement-value", false, "replacement-value")]
    [InlineData(null, true, "")]
    public async Task UpdateRuntimeConfig_WhenAccepted_ShouldReturnTheCommittedSnapshotWithoutCredentials(
        string? password, bool clearPassword, string expectedPassword)
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new K8SApplicationFactory().CreateAsync(cancellationToken: token);
        using var client = ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

        using var response = await client.PutAsJsonAsync(ROUTE,
            new { executionNode = " node-b ", password, clearPassword }, token);

        await AssertSnapshotAsync(response, "node-b", expectedPassword.Length > 0, token);
        var stored = application.Services.GetRequiredService<IK8SRuntimeConfigStore>().GetCurrent();
        Assert.Equal("node-b", stored.ExecutionNode);
        Assert.Equal(expectedPassword, stored.Password);
    }

    [Fact]
    public async Task UpdateRuntimeConfig_WhenReplacingAndClearing_ShouldRejectTheEntireUpdate()
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new K8SApplicationFactory().CreateAsync(cancellationToken: token);
        using var client = ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

        using var response = await client.PutAsJsonAsync(ROUTE,
            new { executionNode = "node-b", password = "replacement-value", clearPassword = true }, token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var stored = application.Services.GetRequiredService<IK8SRuntimeConfigStore>().GetCurrent();
        Assert.Equal("node-a", stored.ExecutionNode);
        Assert.Equal(STORED_PASSWORD, stored.Password);
    }

    private static async Task AssertSnapshotAsync(HttpResponseMessage response, string node, bool hasPassword,
        CancellationToken token)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(token);
        Assert.DoesNotContain(STORED_PASSWORD, body, StringComparison.Ordinal);
        Assert.DoesNotContain("replacement-value", body, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(body);
        var info = document.RootElement.GetProperty("data");
        Assert.Equal(node, info.GetProperty("resolvedExecutionNode").GetString());
        Assert.Equal(hasPassword, info.GetProperty("hasPassword").GetBoolean());
        Assert.DoesNotContain(info.EnumerateObject(), p => p.Name.Equals("password", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class K8SApplicationFactory : MonicaTestApplicationFactory<ModuleK8STests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(K8SPermissions.Group).AllowAnonymous());
            builder.AddResultEnvelope();
            builder.AddK8S(options =>
            {
                options.EnableMinimalApi = true;
                options.RuntimeConfig.ExecutionNode = "node-a";
                options.RuntimeConfig.Password = STORED_PASSWORD;
            });
        }
    }
}
