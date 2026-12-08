using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.AgentCapabilities.Models;
using Monica.AI.Mcp.Internal;
using Monica.AI.Mcp.Models;
using Monica.Modules;

namespace Monica.AI.Mcp.Services;

/// <summary>Loads and validates local MCP exposure before any hosted service starts.</summary>
internal sealed class McpHostExposureLifecycle(
    LocalMcpServerCatalog localCatalog,
    McpHostExposureState exposureState,
    IAgentCapabilityStateStore stateStore,
    IOptions<ModuleMcpOption> options,
    IServiceProvider serviceProvider,
    ILogger<McpHostExposureLifecycle> logger) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        if (!localCatalog.HasLocalOrSkillCandidates)
        {
            exposureState.Publish(McpHostExposureSnapshot.Empty);
            return;
        }

        AgentCapabilityState? state = localCatalog.HasSkillMcpServers
            ? await stateStore.LoadAsync(cancellationToken)
            : null;
        var snapshot = localCatalog.BuildExposureSnapshot(state, exposureState.HttpEndpointsMapped);
        var option = options.Value;
        if (snapshot.HttpServers.Count > 1 && !option.McpHttpStateless)
        {
            throw new InvalidOperationException(
                "Hosting multiple HTTP MCP servers requires McpHttpStateless = true (the default). " +
                "MCP SDK 1.2.0 uses a singleton stateful session manager that is not partitioned by server name.");
        }

        if (exposureState.HttpEndpointsMapped && snapshot.HasExposedHttpServers)
        {
            var names = string.Join(", ", snapshot.HttpServers.Keys.OrderBy(name => name, StringComparer.OrdinalIgnoreCase));
            switch (option.HttpAuthorizationMode)
            {
                case McpHttpAuthorizationMode.Unconfigured:
                    throw new InvalidOperationException(
                        $"HTTP MCP authorization is not configured for servers: {names}. " +
                        "Call RequireHttpAuthorization(...) or AllowAnonymousHttp() explicitly.");
                case McpHttpAuthorizationMode.RequireAuthorization:
                    var policyProvider = serviceProvider.GetService<IAuthorizationPolicyProvider>()
                        ?? throw new InvalidOperationException("HTTP MCP authorization requires ASP.NET Core AddAuthorization().");
                    if (option.McpHttpAuthorizationPolicy is { } policy
                        && await policyProvider.GetPolicyAsync(policy).WaitAsync(cancellationToken) is null)
                    {
                        throw new InvalidOperationException($"HTTP MCP authorization policy '{policy}' was not found.");
                    }

                    break;
                case McpHttpAuthorizationMode.AllowAnonymous:
                    logger.LogWarning("Anonymous HTTP MCP access is enabled for servers: {ServerNames}.", names);
                    break;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        exposureState.Publish(snapshot);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
