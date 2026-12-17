using System.ComponentModel.DataAnnotations;

namespace Monica.Application.Validation.Abstractions;

/// <summary>Exposes the input failures collected during application validation.</summary>
public interface IHasValidationErrors
{
    /// <summary>Gets the original validation results for structured rejection mapping.</summary>
    IList<ValidationResult> ValidationErrors { get; }
}
