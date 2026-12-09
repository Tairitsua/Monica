using System.Reflection;

namespace Monica.SignalR.Models;

/// <summary>Configures the assemblies and candidate documents for SignalR Swagger generation.</summary>
public sealed class SignalRSwaggerOptions
{
    private readonly List<Assembly> _assemblies = [];

    internal IReadOnlyList<Assembly> Assemblies => _assemblies;
    internal string[]? DocumentNames { get; private set; }

    /// <summary>Adds an assembly to scan for annotated hubs and client contracts.</summary>
    /// <returns>The same options instance for fluent configuration.</returns>
    public SignalRSwaggerOptions ScanAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        if (!_assemblies.Contains(assembly)) _assemblies.Add(assembly);
        return this;
    }

    /// <summary>Adds assemblies to scan, preserving order and ignoring duplicates.</summary>
    /// <returns>The same options instance for fluent configuration.</returns>
    public SignalRSwaggerOptions ScanAssemblies(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        foreach (var assembly in assemblies) ScanAssembly(assembly);
        return this;
    }

    /// <summary>Restricts the default candidate selection to one document.</summary>
    /// <returns>The same options instance for fluent configuration.</returns>
    public SignalRSwaggerOptions DisplayInDocument(string documentName) => DisplayInDocuments(documentName);

    /// <summary>
    /// Sets the default candidate document names. An empty array selects all documents, as does the unconfigured default.
    /// </summary>
    /// <remarks>Per-hub document selectors override this selection; concrete hub role admission still applies.</remarks>
    /// <returns>The same options instance for fluent configuration.</returns>
    public SignalRSwaggerOptions DisplayInDocuments(params string[] documentNames)
    {
        ArgumentNullException.ThrowIfNull(documentNames);
        DocumentNames = documentNames.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return this;
    }
}
