using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Models;
using Monica.DevOps.Git.Providers;
using Monica.Modules;

namespace Test.Monica.DevOps.Git.Support;

/// <summary>
/// Minimal provider derived from the built-in GitHub base, standing in for a host-owned subclass.
/// </summary>
internal sealed class DerivedGitHubWebhookProvider(
    IOptions<ModuleGitOption> options,
    ILogger<DerivedGitHubWebhookProvider> logger) : GitHubWebhookProviderBase(options, logger)
{
    protected override Task<GitWebhookProcessResult> HandleGitHubEventAsync(
        string eventName,
        JsonElement payload,
        CancellationToken cancellationToken) =>
        Task.FromResult(GitWebhookProcessResult.SyncRequested(
            GitWebhookTestRequests.RemoteUrl,
            "main",
            eventName,
            "Derived GitHub provider accepted the event."));
}

/// <summary>
/// Minimal provider derived from the built-in GitLab base, standing in for a host-owned subclass.
/// </summary>
internal sealed class DerivedGitLabWebhookProvider(
    IOptions<ModuleGitOption> options,
    ILogger<DerivedGitLabWebhookProvider> logger) : GitLabWebhookProviderBase(options, logger)
{
    protected override Task<GitWebhookProcessResult> HandleGitLabEventAsync(
        string eventName,
        JsonElement payload,
        CancellationToken cancellationToken) =>
        Task.FromResult(GitWebhookProcessResult.SyncRequested(
            GitWebhookTestRequests.RemoteUrl,
            "main",
            eventName,
            "Derived GitLab provider accepted the event."));
}

/// <summary>
/// Custom provider that implements the abstraction directly and owns its request handling.
/// </summary>
internal sealed class RecordingWebhookProvider : IGitWebhookProvider
{
    public int Calls { get; private set; }

    public string ProviderKey => "custom";

    public Task<GitWebhookProcessResult> ProcessAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(GitWebhookProcessResult.Accepted("Custom provider received the request."));
    }
}

internal sealed class UnexpectedWebhookProvider : IGitWebhookProvider
{
    public UnexpectedWebhookProvider() => throw new InvalidOperationException("This provider must not be instantiated.");

    public string ProviderKey => "unexpected";

    public Task<GitWebhookProcessResult> ProcessAsync(HttpRequest request, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("This provider must not process requests.");
}
