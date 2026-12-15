using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using Monica.Core.ExceptionHandling.Abstractions;
using Monica.Core.Localization;
using Monica.Core.Results;
using static Monica.Core.Authorization.Exceptions.AuthorizationException;

namespace Monica.Core.Authorization.Exceptions;

internal sealed class AuthorizationExceptionMapper(IStringLocalizer<AuthorizationResource> messages) : IExceptionResponseMapper
{
    public bool TryMap(HttpContext? httpContext, Exception exception, CancellationToken cancellationToken,
        [NotNullWhen(true)] out Result? response)
    {
        response = exception is AuthorizationException error ? Project(error.Type, httpContext, messages) : null;
        return response is not null;
    }

    internal static Result Project(ExceptionType type, HttpContext? context, IStringLocalizer<AuthorizationResource> messages)
    {
        var (message, code) = type switch
        {
            ExceptionType.AccessTokenExpired => (messages["Authorization:AccessTokenExpired"], ResultErrorCodes.AccessTokenExpired),
            ExceptionType.RefreshTokenExpired => (messages["Authorization:RefreshTokenExpired"], ResultErrorCodes.RefreshTokenExpired),
            ExceptionType.TokenException => (messages["Authorization:TokenException"], ResultErrorCodes.Unauthorized),
            ExceptionType.NotLogin => (messages["Authorization:NotLoggedIn"], ResultErrorCodes.Unauthorized),
            _ => (messages["Authorization:PermissionDenied"], ResultErrorCodes.Forbidden)
        };
        return Result.Failure(message, code == ResultErrorCodes.Forbidden ? ResultStatus.Forbidden : ResultStatus.Unauthorized)
            .SetError(new ResultError(code, ResultTraceId.Capture(context)));
    }
}
