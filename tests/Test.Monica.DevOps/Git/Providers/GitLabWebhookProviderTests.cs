using System.Text;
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

    [Theory]
    [InlineData(GitWebhookTestRequests.GitLabToken)]
    [InlineData("gitlab token with internal spaces")]
    public async Task ProcessAsync_WhenTokenMatchesTheConfiguredToken_ShouldRequestSynchronization(string token)
    {
        var provider = CreateProvider(token);
        var request = GitWebhookTestRequests.CreateRequest(GitWebhookTestRequests.GitLabPushPayload,
            (EVENT_HEADER, "Push Hook"),
            (TOKEN_HEADER, token));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status202Accepted, result.StatusCode);
        Assert.True(result.ShouldSync);
        Assert.Equal(GitWebhookTestRequests.RemoteUrl, result.RepositoryUrl);
        Assert.Equal("main", result.Branch);
        Assert.Equal("Push Hook", result.EventName);
        Assert.True(request.Body.CanRead);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("gitlab-webhook-tokeN")]
    [InlineData("gitlab-webhook-toke")]
    [InlineData("gitlab-webhook-token-extra")]
    [InlineData("another-webhook-token")]
    public async Task ProcessAsync_WhenTokenIsMissingOrDiffers_ShouldRejectBeforeReading(string? token)
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitLabToken);
        using var body = new WebhookBodyProbe("["u8.ToArray(), failOnRead: true);
        var request = GitWebhookTestRequests.CreateRequest(body, null, (TOKEN_HEADER, token));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(result);
        Assert.Equal(0, body.ReadCalls);
        Assert.True(body.CanRead);
    }

    [Fact]
    public async Task ProcessAsync_WhenTokenHeaderIsDuplicated_ShouldRejectBeforeReading()
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitLabToken);
        using var body = new WebhookBodyProbe("[]"u8.ToArray(), failOnRead: true);
        var request = GitWebhookTestRequests.CreateRequest(body, null,
            (TOKEN_HEADER, GitWebhookTestRequests.GitLabToken), (TOKEN_HEADER, GitWebhookTestRequests.GitLabToken));

        AssertRejected(await provider.ProcessAsync(request, TestContext.Current.CancellationToken));
        Assert.Equal(0, body.ReadCalls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    [InlineData(" token")]
    [InlineData("token ")]
    [InlineData("bad\r\ntoken")]
    [InlineData("bad\ttoken")]
    [InlineData("token\u007f")]
    [InlineData("tok\u00e9n")]
    public async Task ProcessAsync_WhenProviderDerivesFromTheBaseWithAnInvalidToken_ShouldRejectBeforeReading(string? token)
    {
        var provider = new DerivedGitLabWebhookProvider(
            GitWebhookTestRequests.CreateOptions(gitLabToken: token), NullLogger<DerivedGitLabWebhookProvider>.Instance);
        using var body = new WebhookBodyProbe("[]"u8.ToArray(), failOnRead: true);
        var request = GitWebhookTestRequests.CreateRequest(body, null, (TOKEN_HEADER, token));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(result);
        Assert.Equal(0, body.ReadCalls);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(" \t ", null)]
    [InlineData("Push Hook", "Push Hook")]
    public async Task ProcessAsync_WhenAuthenticatedWithoutExactlyOneNonBlankEvent_ShouldRejectBeforeReading(
        string? first, string? second)
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitLabToken);
        using var body = new WebhookBodyProbe("["u8.ToArray(), failOnRead: true);
        var request = GitWebhookTestRequests.CreateRequest(body, null, (TOKEN_HEADER, GitWebhookTestRequests.GitLabToken),
            (EVENT_HEADER, first), (EVENT_HEADER, second));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
        Assert.False(result.ShouldSync);
        Assert.Equal(0, body.ReadCalls);
        Assert.True(body.CanRead);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 128)]
    public async Task ProcessAsync_WhenPayloadIsAtOrAboveTheLimit_ShouldEnforceByteLimitAndLeaveBodyOpen(
        bool knownLength, int excessBytes)
    {
        var limit = Encoding.UTF8.GetByteCount(GitWebhookTestRequests.GitLabPushPayload);
        var provider = CreateProvider(GitWebhookTestRequests.GitLabToken, limit);
        var tooLarge = excessBytes > 0;
        var bytes = Encoding.UTF8.GetBytes(GitWebhookTestRequests.GitLabPushPayload + new string(' ', excessBytes));
        using var body = new WebhookBodyProbe(bytes, chunkSize: 7);
        var request = GitWebhookTestRequests.CreateRequest(body, knownLength ? bytes.Length : null,
            (TOKEN_HEADER, GitWebhookTestRequests.GitLabToken), (EVENT_HEADER, "Push Hook"));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(tooLarge ? StatusCodes.Status413PayloadTooLarge : StatusCodes.Status202Accepted, result.StatusCode);
        Assert.Equal(!tooLarge, result.ShouldSync);
        Assert.Equal(knownLength && tooLarge ? 0 : Math.Min(bytes.Length, limit + 1), body.BytesRead);
        if (knownLength && tooLarge)
        {
            Assert.Equal(0, body.ReadCalls);
        }
        Assert.True(body.CanRead);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("\"str\"")]
    [InlineData("{\"project\":\"str\"}")]
    [InlineData("{\"repository\":\"str\"}")]
    [InlineData("{\"project\":{\"git_http_url\":123}}")]
    public async Task ProcessAsync_WhenAuthenticatedPayloadIsMalformed_ShouldReturnBadRequest(string payload)
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitLabToken);
        var request = GitWebhookTestRequests.CreateRequest(payload,
            (TOKEN_HEADER, GitWebhookTestRequests.GitLabToken), (EVENT_HEADER, "Push Hook"));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
        Assert.False(result.ShouldSync);
        Assert.True(request.Body.CanRead);
    }

    [Fact]
    public async Task ProcessAsync_WhenAuthenticatedBodyContainsInvalidUtf8_ShouldReturnBadRequest()
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitLabToken);
        byte[] bytes = [.. "{\"project\":{\"git_http_url\":\""u8, 0xff, .. "\"}}"u8];
        using var body = new MemoryStream(bytes);
        var request = GitWebhookTestRequests.CreateRequest(body, bytes.Length,
            (TOKEN_HEADER, GitWebhookTestRequests.GitLabToken), (EVENT_HEADER, "Push Hook"));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
        Assert.Contains("UTF-8", result.Message);
        Assert.True(body.CanRead);
    }

    [Fact]
    public async Task ProcessAsync_WhenReadingIsCanceled_ShouldPropagateCancellation()
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitLabToken);
        using var body = new WebhookBodyProbe("{}"u8.ToArray());
        var request = GitWebhookTestRequests.CreateRequest(body, null,
            (TOKEN_HEADER, GitWebhookTestRequests.GitLabToken), (EVENT_HEADER, "Push Hook"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.ProcessAsync(request, cancellation.Token));
        Assert.True(body.CanRead);
    }

    private static GitLabWebhookProvider CreateProvider(string token, int maxPayloadBytes = 1024 * 1024) => new(
        GitWebhookTestRequests.CreateOptions(gitLabToken: token, maxPayloadBytes: maxPayloadBytes),
        NullLogger<GitLabWebhookProvider>.Instance);

    private static void AssertRejected(GitWebhookProcessResult result)
    {
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
        Assert.False(result.ShouldSync);
    }
}
