using Microsoft.CodeAnalysis;

namespace Monica.Core.Analyzers;

internal static class CompositionSymbols
{
    internal static INamedTypeSymbol? GetAbstraction(this Compilation compilation, string metadataName) =>
        compilation.GetTypeByMetadataName("Monica.Core.Modularity.Abstractions." + metadataName);

    internal static IMethodSymbol BaseDefinition(this IMethodSymbol method)
    {
        while (method.OverriddenMethod is { } parent)
            method = parent;

        return method.OriginalDefinition;
    }
}
