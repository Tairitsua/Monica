using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Identity;
using Monica.AI.Mcp.Services;
using Monica.AI.Skills.Internal;
using Monica.AI.Skills.AgentCapabilities.Models;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Monica.Modules;

namespace Monica.AI.Mcp.Internal;

/// <summary>
/// Applies request identity, list visibility and opt-in error details on the MCP transport.
/// </summary>
internal sealed class McpServerOptionsConfigurator(
    IOptions<ModuleMcpOption> mcpOptions, LocalMcpServerCatalog catalog,
    IOptionsMonitor<AgentCapabilityState> state, IServiceScopeFactory scopes, CallerPrincipalScope identity) : IConfigureOptions<McpServerOptions>
{
    private const int MAX_ERROR_DETAIL_LENGTH = 2000;

    public void Configure(McpServerOptions options)
    {
        ConfigureToolErrorDetail(options, mcpOptions.Value);
        options.Filters.Request.CallToolFilters.Add(next => async (context, ct) =>
        {
            using var caller = context.User is null ? null : identity.Use(context.User);
            try
            {
                return await next(context, ct);
            }
            catch (OperationHttpFailure failure)
            {
                return new CallToolResult
                {
                    IsError = true,
                    Content = [new TextContentBlock { Text = failure.Payload.GetRawText() }],
                    StructuredContent = failure.Payload.ValueKind == System.Text.Json.JsonValueKind.Object
                        ? failure.Payload : null
                };
            }
        });
        options.Filters.Request.ReadResourceFilters.Add(next => async (context, ct) =>
        {
            using var caller = context.User is null ? null : identity.Use(context.User);
            return await next(context, ct);
        });
        options.Filters.Request.ListToolsFilters.Add(next => async (context, ct) =>
        {
            var result = await next(context, ct);
            var name = context.Server.ServerOptions.ServerInfo?.Name;
            if (name is null || catalog.Find(name) is not { } entry) return result;

            using var caller = context.User is null ? null : identity.Use(context.User);
            await using var scope = scopes.CreateAsyncScope();
            var authorizer = scope.ServiceProvider.GetRequiredService<IPermissionAuthorizer>();
            var denied = new HashSet<string>(StringComparer.Ordinal);
            var availability = new Dictionary<string, PermissionAvailability>(StringComparer.OrdinalIgnoreCase);
            var current = state.CurrentValue;
            foreach (var tool in entry.Tools)
            {
                if (!ScopedTool.Enabled(current, name, tool.SkillName))
                    denied.Add(tool.Name);
                else if (tool.Permission is { } permission)
                {
                    if (!availability.TryGetValue(permission, out var value))
                        availability[permission] = value = await authorizer.EvaluateAvailabilityAsync(permission, ct: ct);
                    if (value == PermissionAvailability.Denied) denied.Add(tool.Name);
                }
            }
            if (denied.Count > 0) result.Tools = result.Tools.Where(tool => !denied.Contains(tool.Name)).ToArray();
            return result;
        });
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
