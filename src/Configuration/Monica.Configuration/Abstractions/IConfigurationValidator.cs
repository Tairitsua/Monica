using Monica.Configuration.Models;

namespace Monica.Configuration.Abstractions;

/// <summary>Validates a caller-owned options instance without reading or writing configuration stores.</summary>
public interface IConfigurationValidator
{
    /// <summary>Runs DataAnnotations and object rules recursively, including collection and enum constraints.</summary>
    IReadOnlyList<ConfigurationValidationIssue> Validate(object options);
}
