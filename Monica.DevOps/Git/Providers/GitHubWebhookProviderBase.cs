using System.Buffers;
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
/// Base class for GitHub webhook providers.
/// </summary>
/// <remarks>
/// Requests are authenticated using the configured <see cref="GitHubWebhookOption.Secret"/> and the exact
/// body bytes. The sealed processing method rejects invalid authentication before inspecting event metadata
/// or parsing JSON.
/// </remarks>
public abstract class GitHubWebhookProviderBase(
    IOptions<ModuleGitOption> options,
    ILogger logger) : GitWebhookProviderBase(logger)
{
    /// <summary>
    /// Gets the startup-frozen module options. Derived providers must not mutate them.
    /// </summary>
    protected ModuleGitOption Option { get; } = options.Value;

    /// <inheritdoc />
    public override string ProviderKey => "github";

    /// <inheritdoc />
    public sealed override async Task<GitWebhookProcessResult> ProcessAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        var secret = Option.GitHubWebhook?.Secret;
        if (string.IsNullOrWhiteSpace(secret))
        {
            return AuthenticationFailed();
        }

        byte[] providedDigest;
        {
            const string SIGNATURE_PREFIX = "sha256=";
            Span<byte> decoded = stackalloc byte[32];
            if (!TryGetSingleHeaderValue(request, "X-Hub-Signature-256", out var signature)
                || signature.Length != SIGNATURE_PREFIX.Length + 64
                || !signature.StartsWith(SIGNATURE_PREFIX, StringComparison.Ordinal)
                || Convert.FromHexString(signature.AsSpan(SIGNATURE_PREFIX.Length), decoded, out _, out _) != OperationStatus.Done)
            {
                return AuthenticationFailed();
            }

            // Keep only the decoded digest across the asynchronous body read.
            providedDigest = decoded.ToArray();
        }

        var body = await ReadRawBodyAsync(request, Option.MaxWebhookPayloadBytes, cancellationToken);
        if (body.ExceededLimit)
        {
            return GitWebhookProcessResult.Rejected(
                "GitHub webhook payload exceeds the maximum allowed size.", StatusCodes.Status413PayloadTooLarge);
        }

        Span<byte> computedDigest = stackalloc byte[32];
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body.Bytes.Span, computedDigest);
        if (!CryptographicOperations.FixedTimeEquals(computedDigest, providedDigest))
        {
            return AuthenticationFailed();
        }

        if (!TryGetSingleHeaderValue(request, "X-GitHub-Event", out var eventName) || string.IsNullOrWhiteSpace(eventName))
        {
            return GitWebhookProcessResult.Rejected(
                "GitHub webhook requires a single non-blank event header.", StatusCodes.Status400BadRequest);
        }

        if (!Utf8.IsValid(body.Bytes.Span))
        {
            return GitWebhookProcessResult.Rejected(
                "GitHub webhook payload is not valid UTF-8.", StatusCodes.Status400BadRequest, eventName);
        }

        JsonDocument payload;
        try
        {
            payload = JsonDocument.Parse(body.Bytes);
        }
        catch (JsonException ex)
        {
            Logger.LogWarning(ex, "Invalid GitHub webhook JSON payload.");
            return GitWebhookProcessResult.Rejected(
                "GitHub webhook payload is not valid JSON.",
                StatusCodes.Status400BadRequest, eventName);
        }

        using (payload)
        {
            if (payload.RootElement.ValueKind != JsonValueKind.Object)
            {
                return GitWebhookProcessResult.Rejected(
                    "GitHub webhook payload must be a JSON object.", StatusCodes.Status400BadRequest, eventName);
            }

            return await HandleGitHubEventAsync(eventName, payload.RootElement, cancellationToken);
        }
    }

    /// <summary>
    /// Handles an authenticated GitHub webhook event with a JSON object payload.
    /// </summary>
    /// <remarks>The document owning <paramref name="payload"/> is disposed when the returned task completes.
    /// Clone the element if it must be retained beyond that lifetime.</remarks>
    protected abstract Task<GitWebhookProcessResult> HandleGitHubEventAsync(
        string eventName,
        JsonElement payload,
        CancellationToken cancellationToken);

    private static GitWebhookProcessResult AuthenticationFailed() =>
        GitWebhookProcessResult.Rejected("GitHub webhook signature validation failed.", StatusCodes.Status401Unauthorized);
}
