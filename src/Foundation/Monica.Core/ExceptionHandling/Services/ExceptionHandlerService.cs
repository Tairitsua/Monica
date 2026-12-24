using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Monica.Core.ExceptionHandling.Abstractions;
using Monica.Core.ExceptionHandling.Exceptions;
using Monica.Core.ExceptionHandling.Models;
using Monica.Core.Execution;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;

namespace Monica.Core.ExceptionHandling.Services;

internal class ExceptionHandlerService(
    ILogger<ExceptionHandlerService> logger,
    IHttpContextAccessor accessor,
    IEnumerable<IExceptionResponseMapper> mappers,
    IMonicaApplicationOptions applicationOptions,
    IJsonSerializerOptionsProvider serializer,
    IResultErrorMessageProvider messages,
    IExceptionResponseDiagnostics? diagnostics = null,
    IEnumerable<IRemoteExceptionDiagnosticsExtractor>? remoteExtractors = null) : IExceptionHandlerService
{
    public Task<Result> HandleCurrentHttpContextAsync(Exception exception, CancellationToken cancellationToken) =>
        HandleAsync(accessor.HttpContext, exception, cancellationToken);

    public void LogException(HttpContext? httpContext, Exception exception, Result response)
    {
        var status = (int)(response.ToHttpStatusCode() ?? System.Net.HttpStatusCode.InternalServerError);
        response.TryGetError(serializer.SerializerOptions, out var error);
        var level = status >= 500 ? LogLevel.Error : LogLevel.Information;
        // Operator logs always keep the full exception object; the host's diagnostic switch only affects the envelope.
        logger.Log(level, exception,
            "Request failed: {ErrorCode}; HTTP {StatusCode}; exception {ExceptionType}; trace {TraceId}",
            error?.Code, status, exception.GetType().Name, error?.TraceId);
    }

    public Task<Result> HandleAsync(HttpContext? httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var exposeDiagnostics = applicationOptions.DebugMode;
        var metadata = new List<KeyValuePair<string, object?>>();
        while (exception is ContextualException contextual)
        {
            metadata.AddRange(contextual.Metadata);
            if (contextual.InnerException is null) break;
            exception = contextual.InnerException;
        }

        // A late cancellation must not hide a known commit from a caller awaiting the local result.
        if (exception is not TransactionPostCommitException) cancellationToken.ThrowIfCancellationRequested();

        Result? result = null;
        foreach (var mapper in mappers)
        {
            if (mapper.TryMap(httpContext, exception, cancellationToken, out result)) break;
        }
        result ??= exception switch
        {
            TransactionPostCommitException committed => Result.Failure("", ResultStatus.InternalError)
                .SetError(new ResultError(ResultErrorCodes.TransactionPostCommitFailed, committed.TraceId)),
            BusinessException business => Result.Failure(business.DisplayMessage, business.ResultStatus)
                .WithDetail(detail: business.TechnicalDetail),
            _ => Result.Failure("", ResultStatus.InternalError)
        };
        // All mappers pass through the same reserved-metadata policy. Outer context cannot replace an error.
        foreach (var entry in metadata.Where(entry => entry.Key != "error"))
            result.SetMetadata(entry.Key, entry.Value);
        // Mappers and post-commit failures can already own a worker identifier. Preserve it without
        // inventing a second correlation for the same failure when no request or activity exists.
        var traceId = httpContext is null && System.Diagnostics.Activity.Current is null
            && result.TryGetError(serializer.SerializerOptions, out var mappedError)
            ? mappedError.TraceId
            : ResultTraceId.Capture(httpContext);
        result.SetMetadata(ResultMetadataKeys.TraceId, traceId);
        result.PrepareForPresentation(serializer.SerializerOptions, messages, traceId,
            exposeReservedDiagnostics: exposeDiagnostics);
        if (exposeDiagnostics)
        {
            var document = ExceptionDiagnosticProjection.GetOrCreate(result);
            document.ExceptionId = ExceptionDiagnosticProjection.Capture(document, exception, remoteExtractors);
            document.Request = new DiagnosticRequest(httpContext?.Request.Method, httpContext?.Request.Path,
                httpContext?.GetEndpoint()?.DisplayName, DateTime.UtcNow);
        }
        // Exception-path diagnostics (call-chain correlation) run after presentation so the reserved-member
        // policy has already been applied.
        diagnostics?.Attach(httpContext, result);
        return Task.FromResult(result);
    }

}
