using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.DevOps.Git.Models;
using Monica.DevOps.Git.Providers;
using Test.Monica.DevOps.Git.Support;
using Xunit;

namespace Test.Monica.DevOps.Git.Providers;

public sealed class GitHubWebhookProviderTests
{
    private const string EVENT_HEADER = "X-GitHub-Event";
    private const string SIGNATURE_HEADER = "X-Hub-Signature-256";

    [Fact]
    public async Task ProcessAsync_WhenSignatureMatchesTheConfiguredSecret_ShouldRequestSynchronization()
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        var payload = GitWebhookTestRequests.GitHubPushPayload;
        var request = GitWebhookTestRequests.CreateRequest(payload,
            (EVENT_HEADER, "push"),
            (SIGNATURE_HEADER, GitWebhookTestRequests.Sign(payload, GitWebhookTestRequests.GitHubSecret)));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status202Accepted, result.StatusCode);
        Assert.True(result.ShouldSync);
        Assert.Equal(GitWebhookTestRequests.RemoteUrl, result.RepositoryUrl);
        Assert.Equal("main", result.Branch);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sha256=unverifiable")]
    [InlineData("sha1=unsupported")]
    public async Task ProcessAsync_WhenSignatureHeaderIsMissingOrMalformed_ShouldRejectTheRequest(string? signature)
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        var request = GitWebhookTestRequests.CreateRequest(GitWebhookTestRequests.GitHubPushPayload,
            (EVENT_HEADER, "push"),
            (SIGNATURE_HEADER, signature));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(result);
    }

    [Fact]
    public async Task ProcessAsync_WhenSignatureWasComputedWithAnotherSecret_ShouldRejectTheRequest()
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        var payload = GitWebhookTestRequests.GitHubPushPayload;
        var request = GitWebhookTestRequests.CreateRequest(payload,
            (EVENT_HEADER, "push"),
            (SIGNATURE_HEADER, GitWebhookTestRequests.Sign(payload, "another-webhook-secret")));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(result);
    }

    [Fact]
    public async Task ProcessAsync_WhenBodyDiffersFromTheSignedPayload_ShouldRejectTheRequest()
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        var payload = GitWebhookTestRequests.GitHubPushPayload;
        var request = GitWebhookTestRequests.CreateRequest(payload,
            (EVENT_HEADER, "push"),
            (SIGNATURE_HEADER, GitWebhookTestRequests.Sign(
                payload.Replace("refs/heads/main", "refs/heads/release", StringComparison.Ordinal),
                GitWebhookTestRequests.GitHubSecret)));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(result);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "sha256=unverifiable")]
    [InlineData("", "sha256=unverifiable")]
    [InlineData(" \t ", "sha256=unverifiable")]
    public async Task ProcessAsync_WhenProviderDerivesFromTheBaseWithoutASecret_ShouldRejectEveryRequest(
        string? secret,
        string? signature)
    {
        var provider = new DerivedGitHubWebhookProvider(
            GitWebhookTestRequests.CreateOptions(gitHubSecret: secret), NullLogger<DerivedGitHubWebhookProvider>.Instance);
        var request = GitWebhookTestRequests.CreateRequest(GitWebhookTestRequests.GitHubPushPayload,
            (EVENT_HEADER, "push"),
            (SIGNATURE_HEADER, signature));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(result);
    }

    private static GitHubWebhookProvider CreateProvider(string secret) => new(
        GitWebhookTestRequests.CreateOptions(gitHubSecret: secret), NullLogger<GitHubWebhookProvider>.Instance);

    private static void AssertRejected(GitWebhookProcessResult result)
    {
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
        Assert.False(result.ShouldSync);
    }
}
