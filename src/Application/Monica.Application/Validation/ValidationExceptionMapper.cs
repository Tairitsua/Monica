using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Monica.Core.ExceptionHandling.Abstractions;
using Monica.Core.Results;

namespace Monica.Application.Validation;

internal class ValidationExceptionMapper(IRequestRejectionFactory rejections) : IExceptionResponseMapper
{
    public bool TryMap(
        HttpContext? httpContext,
        Exception exception,
        CancellationToken cancellationToken,
        [NotNullWhen(true)] out Result? response)
    {
        switch (exception)
        {
            case RequestValidationException validationException:
                response = rejections.FromValidationErrors(httpContext, validationException.ValidationErrors).ToResult();
                return true;
            default:
                response = null;
                return false;
        }
    }
}
