using Monica.Configuration.Models;

namespace Monica.Configuration.Services.Support;

internal static class ConfigurationRuntimeValidationMessageFormatter
{
    internal static string FormatIssue(ConfigurationValidationIssue issue) =>
        $"[{issue.DefinitionKey}] {issue.LogicalPath}: {issue.Message}";

    internal static string FormatDiagnosticReport(ConfigurationValidationReport report) =>
        string.Join(Environment.NewLine, report.Issues.Select(FormatIssue));

    internal static string FormatFailFastReport(ConfigurationValidationReport report) =>
        "Managed configuration validation failed." + Environment.NewLine + FormatDiagnosticReport(report);

    internal static string FormatStartupReport(ConfigurationValidationReport report) =>
        "Startup configuration validation failed." + Environment.NewLine + FormatDiagnosticReport(report);
}
