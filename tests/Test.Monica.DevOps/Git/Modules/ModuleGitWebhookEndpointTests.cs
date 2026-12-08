using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Models;
using Monica.DevOps.Git.Services;
using Monica.DevOps.Git.Services.Support;
using Monica.Modules;
using Monica.Testing.Hosting;
using NSubstitute;
using Test.Monica.DevOps.Git.Support;
using Xunit;

namespace Test.Monica.DevOps.Git.Modules;

public sealed class ModuleGitWebhookEndpointTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostWebhook_WhenAuthenticationIsMissingAndTriggerDisabled_ShouldReturnGenericUnauthorized(bool gitHub)
    {
        var repositoryService = Substitute.For<IGitRepositoryService>();
        await using var application = await CreateApplicationAsync(git => RegisterBuiltIn(git, gitHub),
            repositoryService, webhookEnabled: false);
        using var client = CreateClient(application);
        using var request = CreatePushRequest(gitHub, authenticated: false);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await AssertGenericRejectionAsync(response, "Webhook authentication failed.");
        Assert.Empty(repositoryService.ReceivedCalls());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostWebhook_WhenAuthenticationIsMissingAndTriggerEnabled_ShouldNotLookUpRepository(bool gitHub)
    {
        var repositoryService = Substitute.For<IGitRepositoryService>();
        await using var application = await CreateApplicationAsync(git => RegisterBuiltIn(git, gitHub), repositoryService);
        using var client = CreateClient(application);
        using var request = CreatePushRequest(gitHub, authenticated: false);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await AssertGenericRejectionAsync(response, "Webhook authentication failed.");
        Assert.Empty(repositoryService.ReceivedCalls());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostWebhook_WhenAuthenticatedAndTriggerDisabled_ShouldReturnAcceptedWithoutSync(bool gitHub)
    {
        var repositoryService = Substitute.For<IGitRepositoryService>();
        await using var application = await CreateApplicationAsync(git => RegisterBuiltIn(git, gitHub),
            repositoryService, webhookEnabled: false);
        using var client = CreateClient(application);
        using var request = CreatePushRequest(gitHub);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var json = await ReadResponseAsync(response);
        Assert.False(json.RootElement.GetProperty("shouldSync").GetBoolean());
        Assert.Equal(gitHub ? "github" : "gitlab", json.RootElement.GetProperty("provider").GetString());
        Assert.Empty(repositoryService.ReceivedCalls());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostWebhook_WhenAuthenticatedPayloadExceedsLimit_ShouldReturnGenericPayloadTooLarge(bool gitHub)
    {
        var repositoryService = Substitute.For<IGitRepositoryService>();
        await using var application = await CreateApplicationAsync(git =>
        {
            RegisterBuiltIn(git, gitHub);
            git.Configure(options => options.MaxWebhookPayloadBytes = 1);
        }, repositoryService);
        using var client = CreateClient(application);
        using var request = CreatePushRequest(gitHub);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        await AssertGenericRejectionAsync(response, "Webhook payload exceeds the maximum allowed size.");
        Assert.Empty(repositoryService.ReceivedCalls());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostWebhook_WhenAuthenticatedRepositoryIsNotConfigured_ShouldReturnNotFoundWithoutRawUrl(bool gitHub)
    {
        var repositoryService = Substitute.For<IGitRepositoryService>();
        repositoryService.FindRepositoryByRemoteUrlAsync(GitWebhookTestRequests.RemoteUrl, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<GitRepositoryStatus?>(null));
        await using var application = await CreateApplicationAsync(git => RegisterBuiltIn(git, gitHub), repositoryService);
        using var client = CreateClient(application);
        using var request = CreatePushRequest(gitHub);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var json = await ReadResponseAsync(response);
        var body = json.RootElement;
        Assert.Equal("No configured repository matches the webhook payload.", body.GetProperty("message").GetString());
        Assert.Equal(gitHub ? "github" : "gitlab", body.GetProperty("provider").GetString());
        Assert.Equal(gitHub ? "github" : "gitlab", body.GetProperty("route").GetString());
        Assert.Equal(gitHub ? "push" : "Push Hook", body.GetProperty("eventName").GetString());
        Assert.False(body.GetProperty("shouldSync").GetBoolean());
        Assert.DoesNotContain(GitWebhookTestRequests.RemoteUrl, body.GetRawText());
        await repositoryService.Received(1).FindRepositoryByRemoteUrlAsync(GitWebhookTestRequests.RemoteUrl, Arg.Any<CancellationToken>());
        await repositoryService.DidNotReceive().SyncRepositoryAsync(Arg.Any<string>(), Arg.Any<GitSyncTrigger>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task PostWebhook_WhenAuthenticatedRepositoryMatches_ShouldSyncWithWebhookTrigger(bool gitHub, bool success)
    {
        const string REPOSITORY_ID = "configured-repository";
        var repositoryService = Substitute.For<IGitRepositoryService>();
        repositoryService.FindRepositoryByRemoteUrlAsync(GitWebhookTestRequests.RemoteUrl, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<GitRepositoryStatus?>(new GitRepositoryStatus
            {
                Id = REPOSITORY_ID,
                RemoteUrl = GitWebhookTestRequests.RemoteUrl,
                LocalPath = "working-copy",
                ResolvedLocalPath = "working-copy",
                State = GitRepositorySyncState.Ready,
                IsAvailable = true,
                IsDirty = false,
                WorkingDirectorySizeBytes = 0
            }));
        repositoryService.SyncRepositoryAsync(REPOSITORY_ID, GitSyncTrigger.Webhook, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new GitSyncResult
            {
                RepositoryId = REPOSITORY_ID,
                Trigger = GitSyncTrigger.Webhook,
                Success = success,
                HasChanges = success,
                Message = success ? "Synchronized." : "Synchronization failed."
            }));
        await using var application = await CreateApplicationAsync(git => RegisterBuiltIn(git, gitHub), repositoryService);
        using var client = CreateClient(application);
        using var request = CreatePushRequest(gitHub);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(success ? HttpStatusCode.Accepted : HttpStatusCode.InternalServerError, response.StatusCode);
        using var json = await ReadResponseAsync(response);
        Assert.Equal(REPOSITORY_ID, json.RootElement.GetProperty("repositoryId").GetString());
        Assert.Equal(success, json.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("main", json.RootElement.GetProperty("webhookBranch").GetString());
        await repositoryService.Received(1).FindRepositoryByRemoteUrlAsync(GitWebhookTestRequests.RemoteUrl, Arg.Any<CancellationToken>());
        await repositoryService.Received(1).SyncRepositoryAsync(REPOSITORY_ID, GitSyncTrigger.Webhook, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PostWebhook_WhenCustomProviderIsRegisteredOnExplicitRoute_ShouldDispatchCaseInsensitively()
    {
        var repositoryService = Substitute.For<IGitRepositoryService>();
        await using var application = await CreateApplicationAsync(git => git
            .AddWebhookProvider<RecordingWebhookProvider>("incoming-custom"), repositoryService);
        using var client = CreateClient(application);
        using var request = GitWebhookTestRequests.CreatePostRequest("INCOMING-CUSTOM", "{}");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var json = await ReadResponseAsync(response);
        Assert.Equal("custom", json.RootElement.GetProperty("provider").GetString());
        Assert.Equal("incoming-custom", json.RootElement.GetProperty("route").GetString());
        Assert.False(json.RootElement.GetProperty("shouldSync").GetBoolean());
        var provider = application.Services.GetRequiredKeyedService<IGitWebhookProvider>(
            new GitWebhookProviderServiceKey(typeof(RecordingWebhookProvider)));
        Assert.Equal(1, Assert.IsType<RecordingWebhookProvider>(provider).Calls);
        Assert.Empty(repositoryService.ReceivedCalls());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostWebhook_WhenDerivedProviderUsesFinalOptionRoute_ShouldDispatchAuthenticatedEvent(bool gitHub)
    {
        var repositoryService = Substitute.For<IGitRepositoryService>();
        await using var application = await CreateApplicationAsync(git =>
        {
            if (gitHub)
            {
                git.UseGitHubWebhookProvider<DerivedGitHubWebhookProvider>()
                    .Configure(options => options.GitHubWebhook = new GitHubWebhookOption
                    {
                        RouteSegment = "derived",
                        Secret = GitWebhookTestRequests.GitHubSecret
                    });
            }
            else
            {
                git.UseGitLabWebhookProvider<DerivedGitLabWebhookProvider>()
                    .Configure(options => options.GitLabWebhook = new GitLabWebhookOption
                    {
                        RouteSegment = "derived",
                        Token = GitWebhookTestRequests.GitLabToken
                    });
            }
        }, repositoryService);
        using var client = CreateClient(application);
        using var request = CreatePushRequest(gitHub, route: "derived");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var json = await ReadResponseAsync(response);
        Assert.Equal("derived", json.RootElement.GetProperty("route").GetString());
        await repositoryService.Received(1).FindRepositoryByRemoteUrlAsync(GitWebhookTestRequests.RemoteUrl, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PostWebhook_WhenAnUnkeyedProviderWasAddedAfterMonica_ShouldIgnoreIt()
    {
        var repositoryService = Substitute.For<IGitRepositoryService>();
        await using var application = await CreateApplicationAsync(git =>
            git.AddWebhookProvider<RecordingWebhookProvider>("custom"), repositoryService, addLateUnkeyedProvider: true);
        using var client = CreateClient(application);
        using var request = GitWebhookTestRequests.CreatePostRequest("custom", "{}");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var json = await ReadResponseAsync(response);
        Assert.Equal("custom", json.RootElement.GetProperty("provider").GetString());
        using var unknownRequest = GitWebhookTestRequests.CreatePostRequest("unexpected", "{}");
        using var unknownResponse = await client.SendAsync(unknownRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, unknownResponse.StatusCode);
        Assert.Empty(repositoryService.ReceivedCalls());
    }

    [Fact]
    public async Task HandleAsync_WhenRouteIsUnknown_ShouldNotReadBodyOrActivateAnyProvider()
    {
        var repositoryService = Substitute.For<IGitRepositoryService>();
        await using var application = await CreateApplicationAsync(git =>
            git.AddWebhookProvider<UnexpectedWebhookProvider>("unused"), repositoryService);
        using var body = new WebhookBodyProbe("[]"u8.ToArray(), failOnRead: true);
        var request = GitWebhookTestRequests.CreateRequest(body, null);

        var result = await application.Services.GetRequiredService<GitWebhookEndpointService>()
            .HandleAsync("unknown", request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status404NotFound, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, body.ReadCalls);
        Assert.True(body.CanRead);
        Assert.Empty(repositoryService.ReceivedCalls());
    }

    private static void RegisterBuiltIn(ModuleRegistration<ModuleGit, ModuleGitOption> git, bool gitHub)
    {
        if (gitHub)
        {
            git.UseGitHubWebhookProvider(options => options.Secret = GitWebhookTestRequests.GitHubSecret);
        }
        else
        {
            git.UseGitLabWebhookProvider(options => options.Token = GitWebhookTestRequests.GitLabToken);
        }
    }

    private static HttpRequestMessage CreatePushRequest(bool gitHub, bool authenticated = true, string? route = null)
    {
        if (gitHub)
        {
            var payload = GitWebhookTestRequests.GitHubPushPayload;
            return GitWebhookTestRequests.CreatePostRequest(route ?? "github", payload, ("X-GitHub-Event", "push"),
                ("X-Hub-Signature-256", authenticated ? GitWebhookTestRequests.Sign(payload, GitWebhookTestRequests.GitHubSecret) : null));
        }

        return GitWebhookTestRequests.CreatePostRequest(route ?? "gitlab", GitWebhookTestRequests.GitLabPushPayload,
            ("X-Gitlab-Event", "Push Hook"), ("X-Gitlab-Token", authenticated ? GitWebhookTestRequests.GitLabToken : null));
    }

    private static async Task AssertGenericRejectionAsync(HttpResponseMessage response, string expectedMessage)
    {
        using var json = await ReadResponseAsync(response);
        Assert.Equal(expectedMessage, json.RootElement.GetProperty("message").GetString());
        Assert.False(json.RootElement.GetProperty("shouldSync").GetBoolean());
        Assert.Equal(2, json.RootElement.EnumerateObject().Count());
    }

    private static async Task<JsonDocument> ReadResponseAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

    private static Task<MonicaTestApplication> CreateApplicationAsync(
        Action<ModuleRegistration<ModuleGit, ModuleGitOption>> configure, IGitRepositoryService repositoryService,
        bool webhookEnabled = true, bool addLateUnkeyedProvider = false) =>
        new GitApplicationFactory(configure, webhookEnabled, addLateUnkeyedProvider)
            .CreateAsync(seams => seams.With(repositoryService), TestContext.Current.CancellationToken);

    private static HttpClient CreateClient(MonicaTestApplication application) =>
        ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

    private sealed class GitApplicationFactory(Action<ModuleRegistration<ModuleGit, ModuleGitOption>> configure,
        bool webhookEnabled, bool addLateUnkeyedProvider) : MonicaTestApplicationFactory<ModuleGitWebhookEndpointTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder) => configure(builder
            .AddGit(options => options.EnableMinimalApi = true)
            .UseSyncTriggers(webhookEnabled ? GitSyncTrigger.Webhook : GitSyncTrigger.Manual));

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            if (addLateUnkeyedProvider)
            {
                services.AddSingleton<IGitWebhookProvider, UnexpectedWebhookProvider>();
            }
        }
    }
}
