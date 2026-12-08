using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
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
/// The sealed processing method authenticates requests with the configured <see cref="GitLabWebhookOption.Token"/>
/// before inspecting the event or reading the body. Invalid or missing token configuration fails closed.
/// </remarks>
public abstract class GitLabWebhookProviderBase(
    IOptions<ModuleGitOption> options,
    ILogger logger) : GitWebhookProviderBase(logger)
{
    private readonly ReadOnlyMemory<byte> _expectedTokenHash = options.Value.GitLabWebhook?.GetTokenHash() ?? default;

    /// <summary>
    /// Gets the startup-frozen module options. Derived providers must not mutate them.
    /// </summary>
    protected ModuleGitOption Option { get; } = options.Value;

    /// <inheritdoc />
    public override string ProviderKey => "gitlab";

    /// <inheritdoc />
    public sealed override async Task<GitWebhookProcessResult> ProcessAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        if (_expectedTokenHash.IsEmpty || !TryGetSingleHeaderValue(request, "X-Gitlab-Token", out var token)
            || !ValidateToken(token))
        {
            return GitWebhookProcessResult.Rejected(
                "GitLab webhook token validation failed.", StatusCodes.Status401Unauthorized);
        }

        if (!TryGetSingleHeaderValue(request, "X-Gitlab-Event", out var eventName) || string.IsNullOrWhiteSpace(eventName))
        {
            return GitWebhookProcessResult.Rejected(
                "GitLab webhook requires a single non-blank event header.", StatusCodes.Status400BadRequest);
        }

        var body = await ReadRawBodyAsync(request, Option.MaxWebhookPayloadBytes, cancellationToken);
        if (body.ExceededLimit)
        {
            return GitWebhookProcessResult.Rejected(
                "GitLab webhook payload exceeds the maximum allowed size.", StatusCodes.Status413PayloadTooLarge);
        }

        if (!Utf8.IsValid(body.Bytes.Span))
        {
            return GitWebhookProcessResult.Rejected(
                "GitLab webhook payload is not valid UTF-8.", StatusCodes.Status400BadRequest, eventName);
        }

        JsonDocument payload;
        try
        {
            payload = JsonDocument.Parse(body.Bytes);
        }
        catch (JsonException ex)
        {
            Logger.LogWarning(ex, "Invalid GitLab webhook JSON payload.");
            return GitWebhookProcessResult.Rejected(
                "GitLab webhook payload is not valid JSON.",
                StatusCodes.Status400BadRequest, eventName);
        }

        using (payload)
        {
            if (payload.RootElement.ValueKind != JsonValueKind.Object)
            {
                return GitWebhookProcessResult.Rejected(
                    "GitLab webhook payload must be a JSON object.", StatusCodes.Status400BadRequest, eventName);
            }

            return await HandleGitLabEventAsync(eventName, payload.RootElement, cancellationToken);
        }
    }

    /// <summary>
    /// Handles an authenticated GitLab webhook event with a JSON object payload.
    /// </summary>
    /// <remarks>The document owning <paramref name="payload"/> is disposed when the returned task completes.
    /// Clone the element if it must be retained beyond that lifetime.</remarks>
    protected abstract Task<GitWebhookProcessResult> HandleGitLabEventAsync(
        string eventName,
        JsonElement payload,
        CancellationToken cancellationToken);

    private bool ValidateToken(string token)
    {
        Span<byte> receivedHash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(token), receivedHash);
        return CryptographicOperations.FixedTimeEquals(_expectedTokenHash.Span, receivedHash);
    }
}
