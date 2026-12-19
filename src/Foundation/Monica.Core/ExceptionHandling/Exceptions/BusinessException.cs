using Monica.Core.Results;

namespace Monica.Core.ExceptionHandling.Exceptions;

/// <summary>A rejection with a caller-safe message and an explicit failure status.</summary>
/// <remarks>
/// Let the exception escape the transaction owner to roll back its writes. Catching the exception
/// inside a shared transaction leaves the transaction eligible for commit. EventBus consumers
/// apply their configured processing retry policy to this exception like any other failure.
/// </remarks>
public class BusinessException : Exception
{
    /// <summary>Creates a rejection for the default exception handler.</summary>
    /// <param name="message">Text approved for callers, including when diagnostics are disabled.</param>
    /// <param name="status">A defined failure status. Defaults to <see cref="ResultStatus.BadRequest"/>.</param>
    /// <param name="technicalDetail">Optional context for logs and explicitly enabled diagnostics.</param>
    /// <exception cref="ArgumentOutOfRangeException">The status does not represent a failure.</exception>
    public BusinessException(string message, ResultStatus status = ResultStatus.BadRequest, string? technicalDetail = null)
        : base(technicalDetail is null ? message : $"{message}: {technicalDetail}")
    {
        Result.ValidateFailureStatus(status);
        DisplayMessage = message;
        ResultStatus = status;
        TechnicalDetail = technicalDetail;
    }

    /// <summary>Gets the public result message. The inherited exception message can include diagnostics.</summary>
    public string DisplayMessage { get; }

    /// <summary>Gets the failure status returned to the caller.</summary>
    public ResultStatus ResultStatus { get; }

    /// <summary>Gets the optional diagnostic context.</summary>
    public string? TechnicalDetail { get; }
}
