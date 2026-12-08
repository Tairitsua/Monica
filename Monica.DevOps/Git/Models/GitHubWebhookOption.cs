using Monica.Core.Modularity.Diagnostics.Annotations;

namespace Monica.DevOps.Git.Models;

/// <summary>
/// Configuration for the built-in GitHub webhook provider.
/// </summary>
public class GitHubWebhookOption
{
    /// <summary>
    /// Gets or sets the route segment used by GitHub webhook registration. Defaults to "github".
    /// </summary>
    public string RouteSegment { get; set; } = "github";

    /// <summary>
    /// Gets or sets the provider-level shared secret that authenticates inbound GitHub webhooks through the
    /// <c>X-Hub-Signature-256</c> header.
    /// </summary>
    /// <remarks>
    /// Registering any provider derived from <see cref="Providers.GitHubWebhookProviderBase"/> requires a
    /// non-blank secret at composition. This credential does not isolate repositories from one another;
    /// synchronization is limited to repositories registered by the host.
    /// </remarks>
    [ModuleOptionDiagnosticsSensitive]
    public string? Secret { get; set; }
}
