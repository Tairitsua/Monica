using System.Net.Http.Headers;

namespace Monica.Core.Identity;

/// <summary>Supplies an explicit outgoing credential or null to send anonymously. HTTP handlers can be pooled across requests.</summary>
public interface IOutboundCredentialProvider
{
    ValueTask<AuthenticationHeaderValue?> GetCredentialAsync(CancellationToken cancellationToken = default);
}
