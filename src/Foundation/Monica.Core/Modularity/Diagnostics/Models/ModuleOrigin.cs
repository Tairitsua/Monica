using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Monica.Core.Modularity.Diagnostics.Models;

/// <summary>
/// Classifies a module for diagnostics using its defining assembly and namespace.
/// Naming conventions do not verify a publisher or confer trust, permissions or registration privileges.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ModuleOrigin>))]
public enum ModuleOrigin
{
    /// <summary>Application modules and other modules outside either package convention.</summary>
    Custom,

    /// <summary>A module in <c>Monica.Modules</c> from a <c>Monica.*</c> assembly.</summary>
    Framework,

    /// <summary>A publisher-prefixed ecosystem assembly with its matching <c>.Modules</c> namespace.</summary>
    Ecosystem
}

internal static partial class ModuleOriginClassifier
{
    internal static ModuleOrigin Classify(string assemblyName, string? moduleNamespace)
    {
        if (moduleNamespace == "Monica.Modules")
        {
            return assemblyName.StartsWith("Monica.", StringComparison.Ordinal)
                ? ModuleOrigin.Framework
                : ModuleOrigin.Custom;
        }

        return assemblyName.Length <= 100 && !assemblyName.StartsWith("Monica.", StringComparison.OrdinalIgnoreCase)
            && EcosystemName().IsMatch(assemblyName)
            && moduleNamespace == $"{assemblyName}.Modules"
            ? ModuleOrigin.Ecosystem
            : ModuleOrigin.Custom;
    }

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9]*\.Monica(?:\.[A-Za-z][A-Za-z0-9]*)+\z")]
    private static partial Regex EcosystemName();
}
