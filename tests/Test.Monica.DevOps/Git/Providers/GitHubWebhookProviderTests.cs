using System.Text;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessAsync_WhenSignatureMatchesTheConfiguredSecret_ShouldRequestSynchronization(bool uppercaseHex)
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        var payload = GitWebhookTestRequests.GitHubPushPayload;
        var request = GitWebhookTestRequests.CreateRequest(payload,
            (EVENT_HEADER, "push"),
            (SIGNATURE_HEADER, GitWebhookTestRequests.Sign(payload, GitWebhookTestRequests.GitHubSecret, uppercaseHex)));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status202Accepted, result.StatusCode);
        Assert.True(result.ShouldSync);
        Assert.Equal(GitWebhookTestRequests.RemoteUrl, result.RepositoryUrl);
        Assert.Equal("main", result.Branch);
        Assert.Equal("push", result.EventName);
        Assert.True(request.Body.CanRead);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sha256=unverifiable")]
    [InlineData("sha1=unsupported")]
    [InlineData("SHA256=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("sha256=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("sha256=zaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("sha256=\uFF41aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task ProcessAsync_WhenSignatureHeaderIsMissingOrMalformed_ShouldRejectBeforeReading(string? signature)
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        using var body = new WebhookBodyProbe("["u8.ToArray(), failOnRead: true);
        var request = GitWebhookTestRequests.CreateRequest(body, null, (SIGNATURE_HEADER, signature));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(result);
        Assert.Equal(0, body.ReadCalls);
        Assert.True(body.CanRead);
    }

    [Fact]
    public async Task ProcessAsync_WhenSignatureHeaderIsDuplicated_ShouldRejectBeforeReading()
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        var signature = GitWebhookTestRequests.Sign("{}", GitWebhookTestRequests.GitHubSecret);
        using var body = new WebhookBodyProbe("{}"u8.ToArray(), failOnRead: true);
        var request = GitWebhookTestRequests.CreateRequest(body, null,
            (SIGNATURE_HEADER, signature), (SIGNATURE_HEADER, signature));

        AssertRejected(await provider.ProcessAsync(request, TestContext.Current.CancellationToken));
        Assert.Equal(0, body.ReadCalls);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData(GitWebhookTestRequests.GitHubPushPayload)]
    public async Task ProcessAsync_WhenSignatureDoesNotMatch_ShouldRejectBeforeCheckingEventOrJson(string payload)
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        var request = GitWebhookTestRequests.CreateRequest(payload,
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
        using var body = new WebhookBodyProbe("["u8.ToArray(), failOnRead: true);
        var request = GitWebhookTestRequests.CreateRequest(body, null,
            (SIGNATURE_HEADER, signature));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        AssertRejected(result);
        Assert.Equal(0, body.ReadCalls);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(" \t ", null)]
    [InlineData("push", "push")]
    public async Task ProcessAsync_WhenAuthenticatedWithoutExactlyOneNonBlankEvent_ShouldReturnBadRequest(
        string? first, string? second)
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        var request = GitWebhookTestRequests.CreateRequest(GitWebhookTestRequests.GitHubPushPayload,
            (SIGNATURE_HEADER, GitWebhookTestRequests.Sign(GitWebhookTestRequests.GitHubPushPayload, GitWebhookTestRequests.GitHubSecret)),
            (EVENT_HEADER, first), (EVENT_HEADER, second));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
        Assert.False(result.ShouldSync);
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
        var limit = Encoding.UTF8.GetByteCount(GitWebhookTestRequests.GitHubPushPayload);
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret, limit);
        var tooLarge = excessBytes > 0;
        var bytes = Encoding.UTF8.GetBytes(GitWebhookTestRequests.GitHubPushPayload + new string(' ', excessBytes));
        using var body = new WebhookBodyProbe(bytes, chunkSize: 7);
        var request = GitWebhookTestRequests.CreateRequest(body, knownLength ? bytes.Length : null,
            (SIGNATURE_HEADER, GitWebhookTestRequests.Sign(bytes, GitWebhookTestRequests.GitHubSecret)),
            (EVENT_HEADER, "push"));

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
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessAsync_WhenBodyContainsUtf8Preamble_ShouldAuthenticateTheExactBytes(bool signPreamble)
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        var json = Encoding.UTF8.GetBytes(GitWebhookTestRequests.GitHubPushPayload);
        byte[] bytes = [0xef, 0xbb, 0xbf, .. json];
        using var body = new MemoryStream(bytes);
        var request = GitWebhookTestRequests.CreateRequest(body, bytes.Length,
            (SIGNATURE_HEADER, GitWebhookTestRequests.Sign(signPreamble ? bytes : json, GitWebhookTestRequests.GitHubSecret)),
            (EVENT_HEADER, "push"));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        // The raw signature can be valid even though the JSON byte parser rejects the preamble.
        Assert.Equal(signPreamble ? StatusCodes.Status400BadRequest : StatusCodes.Status401Unauthorized, result.StatusCode);
        Assert.False(result.ShouldSync);
        Assert.True(body.CanRead);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("\"str\"")]
    [InlineData("{\"repository\":\"str\"}")]
    [InlineData("{\"repository\":{\"clone_url\":123}}")]
    public async Task ProcessAsync_WhenAuthenticatedPayloadIsMalformed_ShouldReturnBadRequest(string payload)
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        var request = GitWebhookTestRequests.CreateRequest(payload, (EVENT_HEADER, "push"),
            (SIGNATURE_HEADER, GitWebhookTestRequests.Sign(payload, GitWebhookTestRequests.GitHubSecret)));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
        Assert.False(result.ShouldSync);
        Assert.True(request.Body.CanRead);
    }

    [Fact]
    public async Task ProcessAsync_WhenAuthenticatedBodyContainsInvalidUtf8_ShouldReturnBadRequest()
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        byte[] bytes = [.. "{\"repository\":{\"clone_url\":\""u8, 0xff, .. "\"}}"u8];
        using var body = new MemoryStream(bytes);
        var request = GitWebhookTestRequests.CreateRequest(body, bytes.Length, (EVENT_HEADER, "push"),
            (SIGNATURE_HEADER, GitWebhookTestRequests.Sign(bytes, GitWebhookTestRequests.GitHubSecret)));

        var result = await provider.ProcessAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
        Assert.Contains("UTF-8", result.Message);
        Assert.True(body.CanRead);
    }

    [Fact]
    public async Task ProcessAsync_WhenReadingIsCanceled_ShouldPropagateCancellation()
    {
        var provider = CreateProvider(GitWebhookTestRequests.GitHubSecret);
        using var body = new WebhookBodyProbe("{}"u8.ToArray());
        var request = GitWebhookTestRequests.CreateRequest(body, null, (EVENT_HEADER, "push"),
            (SIGNATURE_HEADER, GitWebhookTestRequests.Sign("{}", GitWebhookTestRequests.GitHubSecret)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.ProcessAsync(request, cancellation.Token));
        Assert.True(body.CanRead);
    }

    private static GitHubWebhookProvider CreateProvider(string secret, int maxPayloadBytes = 1024 * 1024) => new(
        GitWebhookTestRequests.CreateOptions(gitHubSecret: secret, maxPayloadBytes: maxPayloadBytes),
        NullLogger<GitHubWebhookProvider>.Instance);

    private static void AssertRejected(GitWebhookProcessResult result)
    {
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
        Assert.False(result.ShouldSync);
    }
}
