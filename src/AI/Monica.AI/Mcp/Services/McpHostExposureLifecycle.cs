using Microsoft.Extensions.Hosting;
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
    IAgentCapabilityStateSource stateStore,
    IOptions<ModuleMcpOption> options) : IHostedLifecycleService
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

        cancellationToken.ThrowIfCancellationRequested();
        exposureState.Publish(snapshot);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
