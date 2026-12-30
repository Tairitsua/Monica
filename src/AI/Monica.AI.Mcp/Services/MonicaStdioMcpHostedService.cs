using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using Monica.AI.Mcp.Internal;

namespace Monica.AI.Mcp.Services;

/// <summary>
/// Runs Monica's MCP server over stdio only when active MCP catalog entries require stdio transport.
/// </summary>
internal sealed class MonicaStdioMcpHostedService(
    McpHostExposureState exposureState,
    IOptionsFactory<McpServerOptions> optionsFactory,
    ILoggerFactory loggerFactory,
    IServiceProvider serviceProvider,
    IHostApplicationLifetime? lifetime = null) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var snapshot = exposureState.GetRequiredSnapshot();
        if (!snapshot.HasExposedStdioServers)
        {
            return;
        }

        var options = optionsFactory.Create(Options.DefaultName);
        McpTransportOptions.Apply(options, snapshot.StdioImplementation!,
            snapshot.StdioInstructions, snapshot.StdioTools);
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
