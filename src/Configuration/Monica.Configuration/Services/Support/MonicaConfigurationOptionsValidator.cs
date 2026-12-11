using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;

namespace Monica.Configuration.Services.Support;

internal sealed class MonicaConfigurationOptionsValidator<TOptions>(IConfigurationValidator validator)
    : IValidateOptions<TOptions> where TOptions : class
{
    public ValidateOptionsResult Validate(string? name, TOptions options)
    {
        if (name is not null && name != Options.DefaultName) return ValidateOptionsResult.Skip;
        var issues = validator.Validate(options);
        return issues.Count == 0 ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(issues.Select(ConfigurationRuntimeValidationMessageFormatter.FormatIssue));
    }
}
