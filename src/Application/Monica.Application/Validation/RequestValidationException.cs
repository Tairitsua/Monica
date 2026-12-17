using System.ComponentModel.DataAnnotations;
using Monica.Application.Validation.Abstractions;

namespace Monica.Application.Validation;

/// <summary>Reports input errors before the application handler starts.</summary>
/// <param name="validationErrors">Validation results, including any nested member paths.</param>
public class RequestValidationException(IList<ValidationResult> validationErrors)
    : Exception("Request validation failed."), IHasValidationErrors
{
    /// <inheritdoc />
    public IList<ValidationResult> ValidationErrors { get; } = validationErrors;
}
