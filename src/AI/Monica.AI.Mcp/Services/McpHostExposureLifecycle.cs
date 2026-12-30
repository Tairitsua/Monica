using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Monica.AI.Mcp.Internal;
using Monica.AI.Mcp.Models;
using Monica.Modules;

namespace Monica.AI.Mcp.Services;

/// <summary>Loads and validates local MCP exposure before any hosted service starts.</summary>
internal sealed class McpHostExposureLifecycle(
    LocalMcpServerCatalog localCatalog,
    McpHostExposureState exposureState,
    IOptions<ModuleMcpOption> options) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        var snapshot = localCatalog.BuildExposureSnapshot(exposureState.HttpEndpointsMapped);
        var option = options.Value;
        if (snapshot.HttpServers.Count > 1 && !option.McpHttpStateless)
        {
            throw new InvalidOperationException(
                "Hosting multiple HTTP MCP servers requires McpHttpStateless = true (the default). " +
                "MCP SDK 1.2.0 uses a singleton stateful session manager that is not partitioned by server name.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        exposureState.Publish(snapshot);
        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
