using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.DevOps.K8S.Abstractions;
using Monica.DevOps.K8S.Facades;
using Monica.DevOps.K8S.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.DevOps.K8S.Modules;

public sealed class ModuleK8STests
{
    private const string STORED_PASSWORD = "fixture-secret";

    [Fact]
    public async Task GetRuntimeConfig_WhenConfigured_ShouldReturnOnlyPasswordPresence()
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new K8SApplicationFactory().CreateAsync(cancellationToken: token);
        await using var scope = application.CreateScope(token);

        var response = await scope.Resolve<K8SFacade>().GetRuntimeConfigAsync(token);

        AssertSnapshot(response, "node-a", true);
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
        await using var scope = application.CreateScope(token);

        var response = await scope.Resolve<K8SFacade>().SaveRuntimeConfigAsync(
            new K8SRuntimeConfigUpdate { ExecutionNode = " node-b ", Password = password ?? string.Empty, ClearPassword = clearPassword }, token);

        AssertSnapshot(response, "node-b", expectedPassword.Length > 0);
        var stored = application.Services.GetRequiredService<IK8SRuntimeConfigStore>().GetCurrent();
        Assert.Equal("node-b", stored.ExecutionNode);
        Assert.Equal(expectedPassword, stored.Password);
    }

    [Fact]
    public async Task UpdateRuntimeConfig_WhenReplacingAndClearing_ShouldRejectTheEntireUpdate()
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new K8SApplicationFactory().CreateAsync(cancellationToken: token);
        await using var scope = application.CreateScope(token);

        var response = await scope.Resolve<K8SFacade>().SaveRuntimeConfigAsync(
            new K8SRuntimeConfigUpdate { ExecutionNode = "node-b", Password = "replacement-value", ClearPassword = true }, token);

        Assert.Equal(ResultStatus.BadRequest, response.Status);
        Assert.False(string.IsNullOrWhiteSpace(response.Message));
        Assert.Null(response.Data);
        var stored = application.Services.GetRequiredService<IK8SRuntimeConfigStore>().GetCurrent();
        Assert.Equal("node-a", stored.ExecutionNode);
        Assert.Equal(STORED_PASSWORD, stored.Password);
    }

    private static void AssertSnapshot(Result<K8SRuntimeConfigInfo> response, string node, bool hasPassword)
    {
        Assert.Equal(ResultStatus.Ok, response.Status);
        Assert.NotNull(response.Data);
        Assert.Equal(node, response.Data.ResolvedExecutionNode);
        Assert.Equal(hasPassword, response.Data.HasPassword);
        var body = JsonSerializer.Serialize(response.Data);
        Assert.DoesNotContain(STORED_PASSWORD, body, StringComparison.Ordinal);
        Assert.DoesNotContain("replacement-value", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"password\"", body, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class K8SApplicationFactory : MonicaTestApplicationFactory<ModuleK8STests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(K8SPermissions.Group).AllowAnonymous());
            builder.AddK8S(options =>
            {
                options.RuntimeConfig.ExecutionNode = "node-a";
                options.RuntimeConfig.Password = STORED_PASSWORD;
            });
        }
    }
}
