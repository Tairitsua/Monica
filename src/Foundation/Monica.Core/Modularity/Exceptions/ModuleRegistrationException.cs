using System.Collections.Immutable;
using Monica.Core.Modularity.Diagnostics.Models;

namespace Monica.Core.Modularity.Exceptions;

/// <summary>
/// Exception thrown when there are issues with module registration.
/// </summary>
public class ModuleRegistrationException(string message, Exception? innerException = null) : ModuleException(message, innerException)
{
    /// <summary>Evidence for failures attributable to modules in the compiled graph. Empty for host-wide failures.</summary>
    public ImmutableArray<ModuleRegistrationFailure> Failures { get; } = [];

    internal ModuleRegistrationException(string summary, ImmutableArray<ModuleRegistrationFailure> failures,
        Exception? innerException = null)
        : this(summary + Environment.NewLine + string.Join(Environment.NewLine, failures.Select(Format)), innerException)
        => Failures = failures;

    private static string Format(ModuleRegistrationFailure failure) =>
        $"- {failure.Reason} [InclusionPath: " +
        string.Join(" -> ", failure.InclusionPath.Select(step => $"{step.Kind}({step.ModuleId})")) + "]";
}

/// <summary>Portable registration evidence available before the host can resolve its diagnostics facade.</summary>
/// <remarks>The path includes the failing module. Missing features are sorted and empty for other failures.</remarks>
public sealed record ModuleRegistrationFailure(
    string ModuleId,
    string Reason,
    ImmutableArray<string> MissingFeatures,
    ImmutableArray<ModuleInclusionStep> InclusionPath);
