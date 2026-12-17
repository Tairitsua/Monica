using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Monica.Core.ExceptionHandling.Abstractions;
using Monica.Core.ExceptionHandling.Models;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;

namespace Monica.Core.ExceptionHandling.Services;

internal sealed class RequestRejectionFactory(IJsonSerializerOptionsProvider jsonOptions, IResultErrorMessageProvider messages) : IRequestRejectionFactory
{
    private const int MAX_FIELDS = 32;
    private const int MAX_PATH_LENGTH = 256;
    private const int MAX_MESSAGE_LENGTH = 256;

    public RequestRejection FromBindingErrors(HttpContext? context, IEnumerable<ResultFieldError> errors,
        ResultStatus status = ResultStatus.BadRequest) =>
        Create(context, status, ResultErrorCodes.InvalidRequest, errors.Take(MAX_FIELDS).Select(error =>
            new ResultFieldError(Limit(error.Path, MAX_PATH_LENGTH), error.Code, Limit(error.Message, MAX_MESSAGE_LENGTH))).ToArray());

    public RequestRejection FromBadRequest(HttpContext? context, BadHttpRequestException exception)
    {
        var status = exception.StatusCode switch
        {
            StatusCodes.Status413PayloadTooLarge => ResultStatus.PayloadTooLarge,
            StatusCodes.Status415UnsupportedMediaType => ResultStatus.UnsupportedMediaType,
            _ => ResultStatus.BadRequest
        };
        var fields = exception.InnerException is JsonException jsonException
            ? new[] { new ResultFieldError(NormalizePath(jsonException.Path ?? ""), "invalid_format", "Enter a valid value.") }
            : [];
        return Create(context, status, ResultErrorCodes.InvalidRequest, fields);
    }

    public RequestRejection FromValidationErrors(HttpContext? context, IEnumerable<ValidationResult> errors)
    {
        var fields = errors.SelectMany(error => error.MemberNames.DefaultIfEmpty("")
                .Select(member => new ResultFieldError(NormalizePath(member), "invalid",
                    Limit(string.IsNullOrWhiteSpace(error.ErrorMessage) ? "The value did not pass validation." : error.ErrorMessage, MAX_MESSAGE_LENGTH))))
            .Take(MAX_FIELDS).ToArray();
        return Create(context, ResultStatus.BadRequest, ResultErrorCodes.ValidationFailed, fields);
    }

    private RequestRejection Create(HttpContext? context, ResultStatus status, string code, ResultFieldError[] fields)
    {
        var error = new ResultError(code, ResultTraceId.Capture(context), fields: fields);
        var message = status switch
        {
            ResultStatus.PayloadTooLarge => "The request payload is too large.",
            ResultStatus.UnsupportedMediaType => "The request content type is not supported.",
            _ => messages.GetMessage(error)
        };
        return new RequestRejection(status, message, error);
    }

    private string NormalizePath(string path)
    {
        var segments = path.TrimStart('$', '.').Split('.');
        for (var index = 0; index < segments.Length; index++)
        {
            var bracket = segments[index].IndexOf('[');
            var name = bracket < 0 ? segments[index] : segments[index][..bracket];
            var suffix = bracket < 0 ? "" : segments[index][bracket..];
            segments[index] = (jsonOptions.SerializerOptions.PropertyNamingPolicy?.ConvertName(name) ?? name) + suffix;
        }
        return Limit(string.Join('.', segments), MAX_PATH_LENGTH);
    }

    private static string Limit(string value, int maximum) => value.Length <= maximum ? value : value[..maximum];
}
