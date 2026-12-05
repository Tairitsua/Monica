namespace Monica.DevOps.Git.Models;

/// <summary>
/// Configuration for the built-in GitLab webhook provider.
/// </summary>
public class GitLabWebhookOption
{
    /// <summary>
    /// Gets or sets the webhook route segment.
    /// </summary>
    public string RouteSegment { get; set; } = "gitlab";

    /// <summary>
    /// Gets or sets the shared token that authenticates inbound GitLab webhooks through the
    /// <c>X-Gitlab-Token</c> header.
    /// </summary>
    /// <remarks>
    /// Every provider based on <see cref="Providers.GitLabWebhookProviderBase"/> rejects all requests while this value
    /// is blank. Enabling the built-in provider through
    /// <see cref="Monica.Modules.ModuleGitRegistrationExtensions.UseGitLabWebhookProvider"/> fails composition while
    /// it is blank.
    /// </remarks>
    public string? Token { get; set; }

    /// <summary>
    /// Gets or sets whether the built-in provider was enabled through
    /// <see cref="Monica.Modules.ModuleGitRegistrationExtensions.UseGitLabWebhookProvider"/>.
    /// </summary>
    internal bool IsEnabled { get; set; }
}
