using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Models;

namespace Monica.DevOps.Git.Providers;

/// <summary>
/// Base class for webhook providers.
/// </summary>
public abstract class GitWebhookProviderBase(ILogger logger) : IGitWebhookProvider
{
    /// <summary>
    /// Gets the logger.
    /// </summary>
    protected ILogger Logger { get; } = logger;

    /// <inheritdoc />
    public abstract string ProviderKey { get; }

    /// <inheritdoc />
    public abstract Task<GitWebhookProcessResult> ProcessAsync(HttpRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a single non-empty header value without joining multiple values.
    /// </summary>
    protected static bool TryGetSingleHeaderValue(
        HttpRequest request, string headerName, [NotNullWhen(true)] out string? value)
    {
        value = null;
        if (!request.Headers.TryGetValue(headerName, out var values) || values.Count != 1)
        {
            return false;
        }

        value = values[0];
        return !string.IsNullOrEmpty(value);
    }

    /// <summary>
    /// Reads the exact request body bytes up to a positive size limit, without closing the request stream.
    /// </summary>
    /// <remarks>
    /// An oversized declared length is rejected without reading the body. Streaming reads stop as soon as
    /// the limit is exceeded. The returned memory is independent of the rented read buffer.
    /// </remarks>
    protected static async Task<GitWebhookRawBodyResult> ReadRawBodyAsync(
        HttpRequest request,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        var contentLength = request.ContentLength;
        if (contentLength > maxBytes)
        {
            return GitWebhookRawBodyResult.TooLarge;
        }

        const int BUFFER_SIZE = 64 * 1024;
        using var body = new MemoryStream((int)Math.Min(contentLength ?? 0, Math.Min(maxBytes, BUFFER_SIZE)));
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Min(maxBytes, BUFFER_SIZE));
        try
        {
            while (true)
            {
                var readLimit = (int)Math.Min(buffer.Length, (long)maxBytes - body.Length + 1);
                var bytesRead = await request.Body.ReadAsync(buffer.AsMemory(0, readLimit), cancellationToken);
                if (bytesRead == 0)
                {
                    return new GitWebhookRawBodyResult(body.GetBuffer().AsMemory(0, (int)body.Length));
                }

                if (body.Length + bytesRead > maxBytes)
                {
                    return GitWebhookRawBodyResult.TooLarge;
                }

                body.Write(buffer, 0, bytesRead);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Reads a nested string property.
    /// </summary>
    protected static string? GetNestedString(JsonElement element, params string[] path)
    {
        var current = element;
        foreach (var segment in path)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out current))
            {
                return null;
            }
        }

        return current.ValueKind == JsonValueKind.String ? current.GetString() : null;
    }

    /// <summary>
    /// Normalizes a ref string into a branch name.
    /// </summary>
    protected static string? NormalizeBranch(string? gitRef)
    {
        if (string.IsNullOrWhiteSpace(gitRef))
        {
            return null;
        }

        const string prefix = "refs/heads/";
        return gitRef.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? gitRef[prefix.Length..]
            : gitRef;
    }
}
