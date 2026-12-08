using System.Text;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Monica.Modules;

namespace Monica.AI.Mcp.Internal;

/// <summary>
/// Configures opt-in tool failure detail for the SDK options used by Monica's transports.
/// </summary>
internal sealed class McpServerOptionsConfigurator(
    IOptions<ModuleMcpOption> mcpOptions) : IConfigureOptions<McpServerOptions>
{
    private const int MAX_ERROR_DETAIL_LENGTH = 2000;

    public void Configure(McpServerOptions options)
    {
        ConfigureToolErrorDetail(options, mcpOptions.Value);
    }

    internal static void ConfigureToolErrorDetail(McpServerOptions options, ModuleMcpOption moduleOption)
    {
        if (moduleOption.ExposeToolErrorDetail)
        {
            options.Filters.Request.CallToolFilters.Add(WrapToolErrorDetail);
        }
    }

    /// <summary>
    /// Wraps a CallTool pipeline so unhandled tool failures reach the caller as protocol errors carrying their
    /// reason. The SDK collapses everything except McpException messages into a generic invocation error, which
    /// hides argument-binding and unexpected-fault causes from the calling agent.
    /// </summary>
    internal static McpRequestHandler<CallToolRequestParams, CallToolResult> WrapToolErrorDetail(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next)
    {
        return async (context, cancellationToken) =>
        {
            try
            {
                return await next(context, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not McpException)
            {
                throw new McpProtocolException(ComposeErrorDetail(exception), McpErrorCode.InternalError);
            }
        };
    }

    internal static string ComposeErrorDetail(Exception exception)
    {
        var detail = new StringBuilder(exception.GetType().Name).Append(": ").Append(exception.Message);
        for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (string.IsNullOrEmpty(inner.Message))
            {
                continue;
            }

            detail.Append(" -> ").Append(inner.Message);
            if (detail.Length >= MAX_ERROR_DETAIL_LENGTH)
            {
                break;
            }
        }

        return detail.Length <= MAX_ERROR_DETAIL_LENGTH
            ? detail.ToString()
            : detail.ToString(0, MAX_ERROR_DETAIL_LENGTH) + "…";
    }
}
