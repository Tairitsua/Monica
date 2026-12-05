using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.DevOps.Git.Models;
using Monica.Modules;

namespace Monica.DevOps.Git.Providers;

/// <summary>
/// Base class for GitLab webhook providers.
/// </summary>
/// <remarks>
/// Requests are authenticated with the configured <see cref="GitLabWebhookOption.Token"/> and are rejected with
/// <c>401 Unauthorized</c> while it is blank.
/// </remarks>
public abstract class GitLabWebhookProviderBase(
    IOptions<ModuleGitOption> options,
    ILogger logger) : GitWebhookProviderBase(logger)
{
    /// <summary>
    /// Gets the configured module options.
    /// </summary>
    protected ModuleGitOption Option { get; } = options.Value;

    /// <inheritdoc />
    public override string ProviderKey => "gitlab";

    /// <inheritdoc />
    public override string RouteSegment => Option.GitLabWebhook.RouteSegment;

    /// <inheritdoc />
    public override async Task<GitWebhookProcessResult> ProcessAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var eventName = request.Headers["X-Gitlab-Event"].ToString();
            var token = request.Headers["X-Gitlab-Token"].ToString();
            var (_, payload) = await ReadPayloadAsync(request, cancellationToken);

            if (!ValidateToken(token))
            {
                return GitWebhookProcessResult.Rejected(
                    "GitLab webhook token validation failed.",
                    StatusCodes.Status401Unauthorized);
            }

            return await HandleGitLabEventAsync(eventName, payload, cancellationToken);
        }
        catch (JsonException ex)
        {
            Logger.LogWarning(ex, "Invalid GitLab webhook JSON payload.");
            return GitWebhookProcessResult.Rejected(
                "GitLab webhook payload is not valid JSON.",
                StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// Handles a validated GitLab webhook event.
    /// </summary>
    protected abstract Task<GitWebhookProcessResult> HandleGitLabEventAsync(
        string eventName,
        JsonDocument payload,
        CancellationToken cancellationToken);

    private bool ValidateToken(string token)
    {
        var expected = Option.GitLabWebhook.Token;
        // Without a configured token there is nothing to compare against; never accept the request.
        return !string.IsNullOrWhiteSpace(expected)
               && CryptographicOperations.FixedTimeEquals(
                   Encoding.UTF8.GetBytes(expected),
                   Encoding.UTF8.GetBytes(token));
    }
}
