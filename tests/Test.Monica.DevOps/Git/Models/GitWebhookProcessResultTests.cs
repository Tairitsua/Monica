using Microsoft.AspNetCore.Http;
using Monica.DevOps.Git.Models;
using Test.Monica.DevOps.Git.Support;
using Xunit;

namespace Test.Monica.DevOps.Git.Models;

public sealed class GitWebhookProcessResultTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public void Factories_WhenMessageIsBlank_ShouldRejectIt(string? message)
    {
        Assert.ThrowsAny<ArgumentException>(() => GitWebhookProcessResult.Accepted(message!));
        Assert.ThrowsAny<ArgumentException>(() => GitWebhookProcessResult.Rejected(message!, 400));
        Assert.ThrowsAny<ArgumentException>(() =>
            GitWebhookProcessResult.SyncRequested(GitWebhookTestRequests.RemoteUrl, null, null, message!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public void SyncRequested_WhenRepositoryUrlIsBlank_ShouldRejectIt(string? repositoryUrl)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            GitWebhookProcessResult.SyncRequested(repositoryUrl!, null, null, "Accepted."));
    }

    [Theory]
    [InlineData(202)]
    [InlineData(399)]
    [InlineData(600)]
    public void Rejected_WhenStatusCodeIsNotAnHttpError_ShouldRejectIt(int statusCode)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => GitWebhookProcessResult.Rejected("Rejected.", statusCode));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(599)]
    public void Rejected_WhenStatusCodeIsAnHttpError_ShouldPreserveTheStatusAndMetadata(int statusCode)
    {
        var result = GitWebhookProcessResult.Rejected("Rejected.", statusCode, "push");

        Assert.Equal(statusCode, result.StatusCode);
        Assert.Equal("Rejected.", result.Message);
        Assert.Equal("push", result.EventName);
        Assert.False(result.ShouldSync);
        Assert.Null(result.RepositoryUrl);
    }

    [Fact]
    public void Accepted_WhenEventIsIgnored_ShouldPreserveTheEventWithoutRequestingSync()
    {
        var result = GitWebhookProcessResult.Accepted("Ignored.", "ping");

        Assert.Equal(StatusCodes.Status202Accepted, result.StatusCode);
        Assert.Equal("Ignored.", result.Message);
        Assert.Equal("ping", result.EventName);
        Assert.False(result.ShouldSync);
        Assert.Null(result.RepositoryUrl);
    }

    [Fact]
    public void SyncRequested_WhenRepositoryUrlIsProvided_ShouldPreserveSynchronizationMetadata()
    {
        var result = GitWebhookProcessResult.SyncRequested(GitWebhookTestRequests.RemoteUrl, "main", "push", "Accepted.");

        Assert.Equal(StatusCodes.Status202Accepted, result.StatusCode);
        Assert.Equal("Accepted.", result.Message);
        Assert.True(result.ShouldSync);
        Assert.Equal(GitWebhookTestRequests.RemoteUrl, result.RepositoryUrl);
        Assert.Equal("main", result.Branch);
        Assert.Equal("push", result.EventName);
    }
}
