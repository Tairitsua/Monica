using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Localization;
using Monica.Core.Authorization.Exceptions;
using Monica.Core.Localization;
using Monica.Core.Modularity.Models;
using Monica.Core.Results.Abstractions;
using Monica.Core.Results.Services;

namespace Monica.Core.Authorization;

/// <summary>Preserves host challenge and forbid behavior and handles hosts without authentication schemes.</summary>
public sealed class MonicaAuthorizationMiddlewareResultHandler(
    IStringLocalizer<AuthorizationResource> messages,
    IAuthenticationSchemeProvider? schemes = null) : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _native = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Succeeded)
        {
            await next(context);
            return;
        }

        if (policy.AuthenticationSchemes.Count > 0)
        {
            await _native.HandleAsync(next, context, policy, authorizeResult);
            return;
        }

        var challenge = authorizeResult.Challenged;
        var scheme = schemes is null ? null : challenge
            ? await schemes.GetDefaultChallengeSchemeAsync()
            : await schemes.GetDefaultForbidSchemeAsync();
        var response = context.Response;
        if (scheme is not null)
            await _native.HandleAsync(next, context, policy, authorizeResult);
        else
            response.StatusCode = challenge ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;

        if (response.HasStarted || response.StatusCode is not (401 or 403) || response.ContentLength > 0 ||
            response.Body.CanSeek && response.Body.Length > 0 || !IsEnvelope(context.GetEndpoint())) return;

        response.ContentLength = null;
        var type = response.StatusCode == 403 ? AuthorizationException.ExceptionType.PermissionDenied
            : context.Features.Get<AuthorizationException>()?.Type ?? AuthorizationException.ExceptionType.NotLogin;
        await ResultHttpProjection.ToMinimalApiResult(AuthorizationExceptionMapper.Project(type, context, messages))
            .ExecuteAsync(context);
    }

    private static bool IsEnvelope(Endpoint? endpoint)
    {
        if (endpoint?.Metadata.GetMetadata<MonicaMinimalApiMetadata>() is not null) return true;
        var type = endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>()?.MethodInfo.ReturnType;
        if (type is null) return false;
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Task<>) ||
                                   type.GetGenericTypeDefinition() == typeof(ValueTask<>)))
            type = type.GetGenericArguments()[0];
        return typeof(IResultEnvelope).IsAssignableFrom(type);
    }
}
