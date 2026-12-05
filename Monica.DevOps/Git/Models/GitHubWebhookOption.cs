namespace Monica.DevOps.Git.Models;

/// <summary>
/// Configuration for the built-in GitHub webhook provider.
/// </summary>
public class GitHubWebhookOption
{
    /// <summary>
    /// Gets or sets the webhook route segment.
    /// </summary>
    public string RouteSegment { get; set; } = "github";

    /// <summary>
    /// Gets or sets the shared secret that authenticates inbound GitHub webhooks through the
    /// <c>X-Hub-Signature-256</c> header.
    /// </summary>
    /// <remarks>
    /// Every provider based on <see cref="Providers.GitHubWebhookProviderBase"/> rejects all requests while this value
    /// is blank. Enabling the built-in provider through
    /// <see cref="Monica.Modules.ModuleGitRegistrationExtensions.UseGitHubWebhookProvider"/> fails composition while
    /// it is blank.
    /// </remarks>
    public string? Secret { get; set; }

    /// <summary>
    /// Gets or sets whether the built-in provider was enabled through
    /// <see cref="Monica.Modules.ModuleGitRegistrationExtensions.UseGitHubWebhookProvider"/>.
    /// </summary>
    internal bool IsEnabled { get; set; }
}
