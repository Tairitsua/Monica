using Microsoft.AspNetCore.Http;

namespace Monica.DevOps.Git.Models;

/// <summary>
/// Normalized webhook provider processing result.
/// </summary>
public sealed class GitWebhookProcessResult
{
    private GitWebhookProcessResult(
        int statusCode, string message, string? eventName, string? repositoryUrl = null, string? branch = null)
    {
        StatusCode = statusCode;
        Message = message;
        EventName = eventName;
        RepositoryUrl = repositoryUrl;
        Branch = branch;
    }

    /// <summary>
    /// Gets the HTTP status code to return.
    /// </summary>
    public int StatusCode { get; }

    /// <summary>
    /// Gets whether the webhook should trigger synchronization.
    /// </summary>
    public bool ShouldSync => RepositoryUrl is not null;

    /// <summary>
    /// Gets the repository URL to match against host registrations, or null when synchronization is not requested.
    /// </summary>
    public string? RepositoryUrl { get; }

    /// <summary>
    /// Gets the branch name extracted from the payload.
    /// </summary>
    public string? Branch { get; }

    /// <summary>
    /// Gets the source event name.
    /// </summary>
    public string? EventName { get; }

    /// <summary>
    /// Gets the human-readable result message.
    /// </summary>
    public string Message { get; }

    /// <summary>
    /// Creates a result indicating the webhook was accepted but ignored.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="message"/> is blank.</exception>
    public static GitWebhookProcessResult Accepted(string message, string? eventName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new GitWebhookProcessResult(StatusCodes.Status202Accepted, message, eventName);
    }

    /// <summary>
    /// Creates a rejection with a client or server error status code (400 through 599).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="message"/> is blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="statusCode"/> is not in the allowed range.</exception>
    public static GitWebhookProcessResult Rejected(string message, int statusCode, string? eventName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentOutOfRangeException.ThrowIfLessThan(statusCode, 400);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(statusCode, 599);
        return new GitWebhookProcessResult(statusCode, message, eventName);
    }

    /// <summary>
    /// Creates an accepted synchronization request for a non-blank repository URL.
    /// The branch and event name are optional metadata.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="repositoryUrl"/> or <paramref name="message"/> is blank.</exception>
    public static GitWebhookProcessResult SyncRequested(
        string repositoryUrl,
        string? branch,
        string? eventName,
        string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new GitWebhookProcessResult(StatusCodes.Status202Accepted, message, eventName, repositoryUrl, branch);
    }
}
