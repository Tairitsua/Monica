using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core.Modularity.Abstractions;
using Monica.DevOps.K8S.Abstractions;
using Monica.DevOps.Localization;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.Testing.Localization;
using Xunit;

namespace Test.Monica.DevOps.K8S.Modules;

public sealed class ModuleK8STests
{
    private const string STORED_PASSWORD = "test-only-ssh-secret";
    private const string ROUTE = "/k8s/runtime-config";

    [Fact]
    public async Task GetRuntimeConfig_WhenPasswordIsStored_ShouldNotReturnItInTheResponseBody()
    {
        await using var application = await new K8SApplicationFactory().CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        using var response = await client.GetAsync(ROUTE, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(STORED_PASSWORD, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetRuntimeConfig_WhenPasswordIsStored_ShouldReportPresenceWithoutAPasswordMember()
    {
        await using var application = await new K8SApplicationFactory().CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        var info = await ReadRuntimeConfigAsync(application);

        Assert.True(info.GetProperty("hasPassword").GetBoolean());
        Assert.Equal("root", info.GetProperty("userName").GetString());
        Assert.Equal("node-a", info.GetProperty("resolvedExecutionNode").GetString());
    }

    [Fact]
    public async Task UpdateRuntimeConfig_WhenPasswordIsOmitted_ShouldKeepTheStoredPassword()
    {
        await using var application = await new K8SApplicationFactory().CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        using var updated = await client.PutAsJsonAsync(ROUTE,
            new { executionNode = "node-b", userName = "ops", namespaceScope = new[] { "alpha" } },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var stored = application.Services.GetRequiredService<IK8SRuntimeConfigStore>().GetCurrent();
        Assert.Equal("node-b", stored.ExecutionNode);
        Assert.Equal("ops", stored.UserName);
        Assert.Equal(STORED_PASSWORD, stored.Password);
        Assert.True((await ReadRuntimeConfigAsync(application)).GetProperty("hasPassword").GetBoolean());
    }

    [Fact]
    public async Task UpdateRuntimeConfig_WhenPasswordIsSupplied_ShouldStoreItWithoutReturningIt()
    {
        await using var application = await new K8SApplicationFactory().CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        using var updated = await client.PutAsJsonAsync(ROUTE,
            new { executionNode = "node-a", password = "rotated-ssh-secret" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.DoesNotContain("rotated-ssh-secret",
            await updated.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal("rotated-ssh-secret", application.Services.GetRequiredService<IK8SRuntimeConfigStore>().GetCurrent().Password);
        Assert.True((await ReadRuntimeConfigAsync(application, "rotated-ssh-secret")).GetProperty("hasPassword").GetBoolean());
    }

    [Fact]
    public async Task UpdateRuntimeConfig_WhenClearPasswordIsSet_ShouldRemoveTheStoredPassword()
    {
        await using var application = await new K8SApplicationFactory().CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        using var updated = await client.PutAsJsonAsync(ROUTE,
            new { executionNode = "node-a", clearPassword = true },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Empty(application.Services.GetRequiredService<IK8SRuntimeConfigStore>().GetCurrent().Password);
        Assert.False((await ReadRuntimeConfigAsync(application)).GetProperty("hasPassword").GetBoolean());
    }

    [Fact]
    public async Task UpdateRuntimeConfig_WhenPasswordIsSuppliedAndCleared_ShouldReturnBadRequestAndKeepTheStoredPassword()
    {
        await using var application = await new K8SApplicationFactory().CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        using var rejected = await client.PutAsJsonAsync(ROUTE,
            new { executionNode = "changed-node", password = "conflicting-secret", clearPassword = true },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var stored = application.Services.GetRequiredService<IK8SRuntimeConfigStore>().GetCurrent();
        Assert.Equal(STORED_PASSWORD, stored.Password);
        Assert.Equal("node-a", stored.ExecutionNode);
    }

    /// <summary>Reads the runtime configuration and proves the response omits both <paramref name="storedPassword"/> and any password member.</summary>
    private static async Task<JsonElement> ReadRuntimeConfigAsync(MonicaTestApplication application, string storedPassword = STORED_PASSWORD)
    {
        using var client = CreateClient(application);
        using var response = await client.GetAsync(ROUTE, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(storedPassword, body, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(body);
        var info = document.RootElement.GetProperty("data").Clone();
        Assert.DoesNotContain(info.EnumerateObject(),
            property => string.Equals(property.Name, "password", StringComparison.OrdinalIgnoreCase));
        return info;
    }

    private static HttpClient CreateClient(MonicaTestApplication application) =>
        ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

    private sealed class K8SApplicationFactory : MonicaTestApplicationFactory<ModuleK8STests>
    {
        // Module Minimal APIs are opt-in, and projecting a Result needs the envelope module.
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddResultEnvelope();
            builder.AddK8S(options =>
            {
                options.EnableMinimalApi = true;
                options.RuntimeConfig.ExecutionNode = "node-a";
                options.RuntimeConfig.UserName = "root";
                options.RuntimeConfig.Password = STORED_PASSWORD;
            });
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddSingleton<IStringLocalizer<K8SResource>>(new EchoStringLocalizer<K8SResource>());
        }
    }
}
