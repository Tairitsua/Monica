using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Models;
using Monica.DevOps.Git.Services.Support;
using Monica.Modules;

namespace Monica.DevOps.Git.Services;

/// <summary>
/// Handles webhook routing and synchronization orchestration.
/// </summary>
internal sealed class GitWebhookEndpointService(
    GitWebhookRouteTable routes,
    IServiceProvider serviceProvider,
    IGitRepositoryService repositoryService,
    IOptions<ModuleGitOption> options)
{
    private readonly ModuleGitOption _option = options.Value;

    /// <summary>
    /// Processes a webhook request.
    /// </summary>
    public async Task<IResult> HandleAsync(
        string routeSegment,
        HttpRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!routes.Routes.TryGetValue(routeSegment, out var route))
        {
            return Results.Json(new
            {
                message = "Webhook provider is not registered."
            }, statusCode: StatusCodes.Status404NotFound);
        }

        var provider = serviceProvider.GetRequiredKeyedService<IGitWebhookProvider>(route.ServiceKey);
        var providerResult = await provider.ProcessAsync(request, cancellationToken);
        if (!providerResult.ShouldSync)
        {
            if (providerResult.StatusCode == StatusCodes.Status401Unauthorized)
            {
                return Results.Json(new
                {
                    message = "Webhook authentication failed.",
                    shouldSync = false
                }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (providerResult.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Results.Json(new
                {
                    message = "Webhook payload exceeds the maximum allowed size.",
                    shouldSync = false
                }, statusCode: StatusCodes.Status413PayloadTooLarge);
            }

            return Results.Json(new
            {
                message = providerResult.Message,
                provider = provider.ProviderKey,
                route = route.RouteSegment,
                eventName = providerResult.EventName,
                shouldSync = false
            }, statusCode: providerResult.StatusCode);
        }

        if (!_option.IsSyncTriggerEnabled(GitSyncTrigger.Webhook))
        {
            return Results.Json(new
            {
                message = "Git webhook synchronization is disabled by module configuration.",
                provider = provider.ProviderKey,
                route = route.RouteSegment,
                eventName = providerResult.EventName,
                shouldSync = false
            }, statusCode: StatusCodes.Status202Accepted);
        }

        var repository = await repositoryService.FindRepositoryByRemoteUrlAsync(providerResult.RepositoryUrl!, cancellationToken);
        if (repository is null)
        {
            return Results.Json(new
            {
                message = "No configured repository matches the webhook payload.",
                provider = provider.ProviderKey,
                route = route.RouteSegment,
                eventName = providerResult.EventName,
                shouldSync = false
            }, statusCode: StatusCodes.Status404NotFound);
        }

        var syncResult = await repositoryService.SyncRepositoryAsync(repository.Id, GitSyncTrigger.Webhook, cancellationToken);
        return Results.Json(new
        {
            message = syncResult.Message,
            provider = provider.ProviderKey,
            route = route.RouteSegment,
            eventName = providerResult.EventName,
            repositoryId = repository.Id,
            syncResult.Trigger,
            syncResult.Success,
            syncResult.HasChanges,
            syncResult.PreviousCommit,
            syncResult.CurrentCommit,
            webhookBranch = providerResult.Branch
        }, statusCode: syncResult.Success ? StatusCodes.Status202Accepted : StatusCodes.Status500InternalServerError);
    }
}
