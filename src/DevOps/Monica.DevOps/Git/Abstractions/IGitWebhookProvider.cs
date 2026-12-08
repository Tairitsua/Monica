using Microsoft.AspNetCore.Http;
using Monica.DevOps.Git.Models;

namespace Monica.DevOps.Git.Abstractions;

/// <summary>
/// Processes inbound webhook requests and normalizes them into Git update signals.
/// </summary>
/// <remarks>
/// Providers are registered as singletons on explicit routes owned by the Git module.
/// A provider owns request authentication and must authenticate before requesting synchronization.
/// </remarks>
public interface IGitWebhookProvider
{
    /// <summary>
    /// Gets the provider identifier.
    /// </summary>
    string ProviderKey { get; }

    /// <summary>
    /// Authenticates and processes the request without disposing its body stream.
    /// </summary>
    /// <exception cref="OperationCanceledException">Processing was canceled.</exception>
    Task<GitWebhookProcessResult> ProcessAsync(HttpRequest request, CancellationToken cancellationToken = default);
}
