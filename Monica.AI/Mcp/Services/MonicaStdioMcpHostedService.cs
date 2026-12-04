using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace Monica.AI.Mcp.Services;

/// <summary>
/// Captures the MCP server options during host startup and runs Monica's MCP server over stdio only when active
/// MCP catalog entries require stdio transport.
/// </summary>
internal sealed class MonicaStdioMcpHostedService(
    MonicaMcpCatalog catalog,
    IOptions<McpServerOptions> serverOptions,
    ILoggerFactory loggerFactory,
    IServiceProvider serviceProvider,
    IHostApplicationLifetime? lifetime = null) : BackgroundService
{
    /// <summary>
    /// Resolves the MCP server options on the starting thread before background execution is scheduled.
    /// </summary>
    /// <remarks>
    /// <c>BackgroundService.StartAsync</c> defers <c>ExecuteAsync</c> to the thread pool. Resolving the options here
    /// takes the skill exposure snapshot while the host is still starting, so an exposure change made after startup
    /// is served only after a restart.
    /// </remarks>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _ = serverOptions.Value;
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = serverOptions.Value;
        if (!catalog.HasStdioServers || options.ToolCollection is not { IsEmpty: false })
        {
            return;
        }

        await using var transport = new StdioServerTransport(options, loggerFactory);
        await using var server = McpServer.Create(transport, options, loggerFactory, serviceProvider);

        try
        {
            await server.RunAsync(stoppingToken);
        }
        finally
        {
            lifetime?.StopApplication();
        }
    }
}
