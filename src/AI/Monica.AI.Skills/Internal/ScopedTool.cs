using System.Diagnostics;
using System.Security.Claims;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.Identity;
using Monica.AI.Skills.AgentCapabilities.Models;

namespace Monica.AI.Skills.Internal;

internal sealed class ScopedTool(AIFunction target, string endpoint, string id, string name, string? skill,
    string? server, IServiceScopeFactory scopes, IOptionsMonitor<AgentCapabilityState> state,
    ILogger<ToolCatalog> logger) : DelegatingAIFunction(target)
{
    // Keep the public tracing source independent of the package name.
    private static readonly ActivitySource ACTIVITIES = new("Monica.Skills");

    public override string Name => name;

    internal static bool Enabled(AgentCapabilityState state, string? server, string? skill) =>
        (server is null ? state.SkillsEnabled : state.McpEnabled && state.IsEntryEnabled(AgentCapabilityKind.Mcp, server)) &&
        (skill is null || state.SkillsEnabled && state.IsEntryEnabled(AgentCapabilityKind.Skill, skill));

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var activity = ACTIVITIES.StartActivity("agent.tool.invoke");
        activity?.SetTag("agent.endpoint", endpoint);
        activity?.SetTag("agent.tool.id", id);
        var started = Stopwatch.GetTimestamp();
        var outcome = "failed";
        string? actor = null;
        var traceId = Activity.Current?.TraceId.ToString();
        try
        {
            if (!Enabled(state.CurrentValue, server, skill))
                throw new InvalidOperationException($"Tool '{name}' is currently disabled.");

            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var caller = await services.GetRequiredService<ICallerPrincipalResolver>().GetPrincipalAsync(ct);
            actor = caller.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? caller.FindFirst("sub")?.Value;
            activity?.SetTag("enduser.id", actor);
            using var identity = services.GetRequiredService<CallerPrincipalScope>().Use(caller);
            var result = await InnerFunction.InvokeAsync(new AIFunctionArguments(arguments) { Services = services, Context = arguments.Context }, ct);
            outcome = "completed";
            return result;
        }
        catch (OperationHttpFailure failure) when (server is null)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            return failure.Payload;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        catch
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        finally
        {
            activity?.SetTag("agent.tool.outcome", outcome);
            logger.LogInformation("Agent tool {ToolId} at {Endpoint} for {CallerId} {Outcome} in {ElapsedMs} ms (trace {TraceId})",
                id, endpoint, actor, outcome, Stopwatch.GetElapsedTime(started).TotalMilliseconds, traceId);
        }
    }
}
