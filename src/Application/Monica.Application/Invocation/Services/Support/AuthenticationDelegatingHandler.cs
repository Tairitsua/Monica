using Monica.Core.Identity;

namespace Monica.Modules;

/// <summary>Preserves explicit request credentials. Unconfigured clients send no ambient credentials.</summary>
internal sealed class AuthenticationDelegatingHandler(IOutboundCredentialProvider? credentials = null) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Headers.Authorization is null && credentials is not null)
            request.Headers.Authorization = await credentials.GetCredentialAsync(cancellationToken);
        return await base.SendAsync(request, cancellationToken);
    }
}
