using System.Security.Cryptography;
using System.Text;
using Monica.Core.Modularity.Diagnostics.Annotations;

namespace Monica.DevOps.Git.Models;

/// <summary>
/// Configuration for the built-in GitLab webhook provider.
/// </summary>
public class GitLabWebhookOption
{
    /// <summary>
    /// Gets or sets the route segment used by GitLab webhook registration. Defaults to "gitlab".
    /// </summary>
    public string RouteSegment { get; set; } = "gitlab";

    /// <summary>
    /// Gets or sets the provider-level shared token that authenticates inbound GitLab webhooks through the
    /// <c>X-Gitlab-Token</c> header.
    /// </summary>
    /// <remarks>
    /// Registering any provider derived from <see cref="Providers.GitLabWebhookProviderBase"/> requires a
    /// non-blank token at composition. For HTTP header interoperability, it must contain only printable US-ASCII
    /// characters (0x20 through 0x7E), without leading or trailing whitespace. Internal spaces are allowed.
    /// This credential does not isolate repositories from one another; synchronization is limited to repositories
    /// registered by the host.
    /// </remarks>
    [ModuleOptionDiagnosticsSensitive]
    public string? Token { get; set; }

    private ReadOnlyMemory<byte> _tokenHash;

    internal bool FreezeTokenHash()
    {
        _tokenHash = ComputeTokenHash(Token);
        return !_tokenHash.IsEmpty;
    }

    // Direct provider construction with IOptions need not have run module composition.
    internal ReadOnlyMemory<byte> GetTokenHash() => _tokenHash.IsEmpty ? ComputeTokenHash(Token) : _tokenHash;

    private static ReadOnlyMemory<byte> ComputeTokenHash(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || char.IsWhiteSpace(token[0]) || char.IsWhiteSpace(token[^1]))
        {
            return default;
        }

        foreach (var character in token)
        {
            if (character is < '\x20' or > '\x7E')
            {
                return default;
            }
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(token));
    }
}
