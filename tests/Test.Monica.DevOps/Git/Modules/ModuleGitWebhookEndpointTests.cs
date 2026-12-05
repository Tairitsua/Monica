using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.DevOps.Git.Support;
using Xunit;

namespace Test.Monica.DevOps.Git.Modules;

public sealed class ModuleGitWebhookEndpointTests
{
    [Fact]
    public async Task PostGitHubWebhook_WhenSignatureIsValid_ShouldPassSignatureValidation()
    {
        await using var application = await CreateApplicationAsync(git =>
            git.UseGitHubWebhookProvider(options => options.Secret = GitWebhookTestRequests.GitHubSecret));
        using var client = CreateClient(application);
        var payload = GitWebhookTestRequests.GitHubPushPayload;

        var response = await client.SendAsync(GitWebhookTestRequests.CreatePostRequest("github", payload,
                ("X-GitHub-Event", "push"),
                ("X-Hub-Signature-256", GitWebhookTestRequests.Sign(
                    payload, GitWebhookTestRequests.GitHubSecret))),
            TestContext.Current.CancellationToken);

        // No repository is registered, so an authenticated push stops at repository lookup.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("No configured repository matches",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PostGitHubWebhook_WhenSignatureIsMissing_ShouldReturnUnauthorized()
    {
        await using var application = await CreateApplicationAsync(git =>
            git.UseGitHubWebhookProvider(options => options.Secret = GitWebhookTestRequests.GitHubSecret));
        using var client = CreateClient(application);

        var response = await client.SendAsync(GitWebhookTestRequests.CreatePostRequest("github",
                GitWebhookTestRequests.GitHubPushPayload, ("X-GitHub-Event", "push")),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PostGitHubWebhook_WhenProviderDerivesFromTheBaseWithoutASecret_ShouldReturnUnauthorized()
    {
        await using var application = await CreateApplicationAsync(git => git.AddWebhookProvider<DerivedGitHubWebhookProvider>());
        using var client = CreateClient(application);

        var response = await client.SendAsync(GitWebhookTestRequests.CreatePostRequest("github",
                GitWebhookTestRequests.GitHubPushPayload, ("X-GitHub-Event", "push")),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PostGitLabWebhook_WhenTokenIsValid_ShouldPassTokenValidation()
    {
        await using var application = await CreateApplicationAsync(git =>
            git.UseGitLabWebhookProvider(options => options.Token = GitWebhookTestRequests.GitLabToken));
        using var client = CreateClient(application);

        var response = await client.SendAsync(GitWebhookTestRequests.CreatePostRequest("gitlab",
                GitWebhookTestRequests.GitLabPushPayload,
                ("X-Gitlab-Event", "Push Hook"),
                ("X-Gitlab-Token", GitWebhookTestRequests.GitLabToken)),
            TestContext.Current.CancellationToken);

        // No repository is registered, so an authenticated push stops at repository lookup.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("No configured repository matches",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PostGitLabWebhook_WhenTokenIsMissing_ShouldReturnUnauthorized()
    {
        await using var application = await CreateApplicationAsync(git =>
            git.UseGitLabWebhookProvider(options => options.Token = GitWebhookTestRequests.GitLabToken));
        using var client = CreateClient(application);

        var response = await client.SendAsync(GitWebhookTestRequests.CreatePostRequest("gitlab",
                GitWebhookTestRequests.GitLabPushPayload, ("X-Gitlab-Event", "Push Hook")),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PostGitLabWebhook_WhenProviderDerivesFromTheBaseWithoutAToken_ShouldReturnUnauthorized()
    {
        await using var application = await CreateApplicationAsync(git => git.AddWebhookProvider<DerivedGitLabWebhookProvider>());
        using var client = CreateClient(application);

        var response = await client.SendAsync(GitWebhookTestRequests.CreatePostRequest("gitlab",
                GitWebhookTestRequests.GitLabPushPayload, ("X-Gitlab-Event", "Push Hook")),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PostCustomWebhook_WhenCustomProviderOwnsItsRequests_ShouldReachTheProviderWithoutSecrets()
    {
        await using var application = await CreateApplicationAsync(git => git.AddWebhookProvider<RecordingWebhookProvider>());
        using var client = CreateClient(application);

        var response = await client.SendAsync(GitWebhookTestRequests.CreatePostRequest(
                RecordingWebhookProvider.ROUTE_SEGMENT, "{}"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(1, Assert.Single(
            application.Services.GetServices<IGitWebhookProvider>().OfType<RecordingWebhookProvider>()).Calls);
    }

    private static Task<MonicaTestApplication> CreateApplicationAsync(
        Action<ModuleRegistration<ModuleGit, ModuleGitOption>> configure) =>
        new GitApplicationFactory(configure).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

    private static HttpClient CreateClient(MonicaTestApplication application) =>
        ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

    private sealed class GitApplicationFactory(Action<ModuleRegistration<ModuleGit, ModuleGitOption>> configure)
        : MonicaTestApplicationFactory<ModuleGitWebhookEndpointTests>
    {
        // The webhook route belongs to the module's Minimal API surface, which the host enables per module.
        protected override void ConfigureMonica(IMonicaBuilder builder) => configure(builder
            .AddGit(options => options.EnableMinimalApi = true)
            .UseSyncTriggers(GitSyncTrigger.Webhook));
    }
}
