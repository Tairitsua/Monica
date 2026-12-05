using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.DevOps.Git.Models;
using Monica.DevOps.Git.Providers;
using Test.Monica.DevOps.Git.Support;
using Xunit;

namespace Test.Monica.DevOps.Git.Providers;

public sealed class GitLabWebhookProviderTests
{
    private const string EVENT_HEADER = "X-Gitlab-Event";
    private const string TOKEN_HEADER = "X-Gitlab-Token";

    [Fact]
    public async Task ProcessAsync_WhenTokenMatchesTheConfiguredToken_ShouldRequestSynchronization()
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitLabToken);
        var request = GitWebhookTestRequests.CreateRequest(GitWebhookTestRequests.GitLabPushPayload,
            (EVENT_HEADER, "Push Hook"),
            (TOKEN_HEADER, GitWebhookTestRequests.GitLabToken));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status202Accepted, result.StatusCode);
        Assert.True(result.ShouldSync);
        Assert.Equal(GitWebhookTestRequests.RemoteUrl, result.RepositoryUrl);
        Assert.Equal("main", result.Branch);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("gitlab-webhook-tokeN")]
    [InlineData("gitlab-webhook-toke")]
    [InlineData("gitlab-webhook-token-extra")]
    [InlineData("another-webhook-token")]
    public async Task ProcessAsync_WhenTokenIsMissingOrDiffers_ShouldRejectTheRequest(string? token)
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitLabToken);
        var request = GitWebhookTestRequests.CreateRequest(GitWebhookTestRequests.GitLabPushPayload,
            (EVENT_HEADER, "Push Hook"),
            (TOKEN_HEADER, token));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(result);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "any-token")]
    [InlineData("", "any-token")]
    [InlineData(" \t ", "any-token")]
    public async Task ProcessAsync_WhenProviderDerivesFromTheBaseWithoutAToken_ShouldRejectEveryRequest(
        string? token,
        string? header)
    {
        var provider = new DerivedGitLabWebhookProvider(
            GitWebhookTestRequests.CreateOptions(gitLabToken: token), NullLogger<DerivedGitLabWebhookProvider>.Instance);
        var request = GitWebhookTestRequests.CreateRequest(GitWebhookTestRequests.GitLabPushPayload,
            (EVENT_HEADER, "Push Hook"),
            (TOKEN_HEADER, header));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(result);
    }

    private static GitLabWebhookProvider CreateProvider(string token) => new(
        GitWebhookTestRequests.CreateOptions(gitLabToken: token), NullLogger<GitLabWebhookProvider>.Instance);

    private static void AssertRejected(GitWebhookProcessResult result)
    {
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
        Assert.False(result.ShouldSync);
    }
}
