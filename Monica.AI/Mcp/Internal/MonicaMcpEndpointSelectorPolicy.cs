using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Monica.Modules;

namespace Monica.AI.Mcp.Internal;

internal sealed class MonicaMcpEndpointMetadata;

/// <summary>Rejects routes for servers absent from the fixed local HTTP exposure.</summary>
internal sealed class MonicaMcpEndpointSelectorPolicy(McpHostExposureState exposureState)
    : MatcherPolicy, IEndpointSelectorPolicy
{
    public override int Order => 0;

    public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints)
    {
        return endpoints.Any(endpoint => endpoint.Metadata.GetMetadata<MonicaMcpEndpointMetadata>() is not null);
    }

    public Task ApplyAsync(HttpContext httpContext, CandidateSet candidates)
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            if (!candidates.IsValidCandidate(i)
                || candidates[i].Endpoint.Metadata.GetMetadata<MonicaMcpEndpointMetadata>() is null)
            {
                continue;
            }

            var snapshot = exposureState.GetRequiredSnapshot();
            if (candidates[i].Values?[ModuleMcpOption.HTTP_SERVER_ROUTE_VALUE] is not string serverName
                || !snapshot.HttpServers.ContainsKey(serverName))
            {
                candidates.SetValidity(i, false);
            }
        }

        return Task.CompletedTask;
    }
}
