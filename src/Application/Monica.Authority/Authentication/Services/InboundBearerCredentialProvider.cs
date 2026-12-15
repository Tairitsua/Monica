using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Monica.Core.Identity;

namespace Monica.Authority.Authentication.Services;

internal sealed class InboundBearerCredentialProvider(IHttpContextAccessor http, CallerPrincipalScope caller)
    : IOutboundCredentialProvider
{
    public ValueTask<AuthenticationHeaderValue?> GetCredentialAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = http.HttpContext;
        if (context is null || caller.Current is { } principal && !principal.Identities.Any(identity => identity.IsAuthenticated))
            return ValueTask.FromResult<AuthenticationHeaderValue?>(null);

        if (AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var header)
            && header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(header.Parameter))
            return ValueTask.FromResult<AuthenticationHeaderValue?>(header);

        var token = context.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Properties?.GetTokenValue("access_token");
        return ValueTask.FromResult(string.IsNullOrWhiteSpace(token) ? null : new AuthenticationHeaderValue("Bearer", token));
    }
}
