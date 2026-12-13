using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Monica.Generators.ChangeDataGenerator;

/// <summary>
/// Generates change data for classes implementing <c>IChangeTrackedEntity</c>.
/// Each navigation path stops before revisiting a type, including the root entity.
/// </summary>
[Generator]
public class ChangeDataGenerator : IIncrementalGenerator
{
    private const string GenerateChangeItemDataAttributeName = "Monica.ApplicationModel.ChangeTracking.Annotations.GenerateChangeDataAttribute";
    private const string ChangeTrackedEntityInterfaceName = "Monica.Repository.ChangeTracking.Abstractions.IChangeTrackedEntity";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        //Debugger.Launch();
        // No need to generate properties files anymore, use interface detection

        var candidateClasses = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) => ctx.Node as ClassDeclarationSyntax)
            .Where(static classSyntax => classSyntax is not null)
            .Select(static (classSyntax, _) => classSyntax!);

        // Find classes that implement the change-tracked entity interface and check these classes first.
        var tracingDataEntities = candidateClasses
            .Combine(context.CompilationProvider)
            .Select(static (pair, _) => GetOptimizedEntityInfo(pair.Right, pair.Left))
            .Where(static info => info is not null)
            .Select(static (info, _) => info!);

        var generationInputs = context.CompilationProvider.Combine(tracingDataEntities.Collect());

        // Generate code for all detected entities (with deduplication for partial classes)
        context.RegisterSourceOutput(generationInputs, (ctx, input) =>
        {
            var (compilation, entities) = input;

            // Deduplication: Use HashSet to ensure each entity is processed only once
            var uniqueEntities = new HashSet<EntityGenerationInfo>(entities);
            var analyzer = new EntityAnalyzer(compilation, ctx.CancellationToken);
            
            foreach (var entity in uniqueEntities)
            {
                try
                {
                    GenerateChangeItemDataForEntity(ctx, entity, analyzer);
                }
                catch (Exception ex)
                {
                    // Generate diagnostic information instead of throwing exceptions
                    var diagnostic = Diagnostic.Create(
                        new DiagnosticDescriptor(
                            "MOGEN001", 
                            "ChangeItemData generation failed", 
                            $"Failed to generate ChangeItemData for {entity.EntitySymbol.Name}: {ex.Message}", 
                            "Monica.Generators", 
                            DiagnosticSeverity.Warning, 
                            isEnabledByDefault: true),
                        Location.None);
                    
                    ctx.ReportDiagnostic(diagnostic);
                }
            }
        });
    }

    /// <summary>
    /// Optimized entity information acquisition method: first check the change-tracked entity interface, and then check the generation attribute.
    /// </summary>
    private static EntityGenerationInfo? GetOptimizedEntityInfo(
        Compilation compilation,
        ClassDeclarationSyntax classSyntax)
    {
        var semanticModel = compilation.GetSemanticModel(classSyntax.SyntaxTree);
        if (semanticModel.GetDeclaredSymbol(classSyntax) is not INamedTypeSymbol entitySymbol)
            return null;

        var changeTrackedEntitySymbol = compilation.GetTypeByMetadataName(ChangeTrackedEntityInterfaceName);
        if (changeTrackedEntitySymbol == null)
            return null;

        // First check whether the change-tracked entity interface is implemented.
        if (!ImplementsInterface(entitySymbol, changeTrackedEntitySymbol))
            return null;

        var generateChangeItemDataAttributeSymbol = compilation.GetTypeByMetadataName(GenerateChangeItemDataAttributeName);

        // Then check if there is a generation attribute and, if so, use its settings.
        var generateAttribute = generateChangeItemDataAttributeSymbol == null
            ? null
            : entitySymbol.GetAttributes()
                .FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(
                    a.AttributeClass,
                    generateChangeItemDataAttributeSymbol));

        return new EntityGenerationInfo(
            entitySymbol,
            GetAttributeArgumentValue<string?>(generateAttribute, "Namespace"),
            GetAttributeArgumentValue<string?>(generateAttribute, "ClassName"),
            GetAttributeArgumentValue<bool>(generateAttribute, "IncludeDebugInfo"));
    }


    /// <summary>
    /// Generate change-item data code for entities.
    /// </summary>
    private static void GenerateChangeItemDataForEntity(
        SourceProductionContext context,
        EntityGenerationInfo entityInfo,
        EntityAnalyzer analyzer)
    {
        var entitySymbol = entityInfo.EntitySymbol;
        var analysisResult = analyzer.AnalyzeEntity(entitySymbol);
        
        if (analysisResult == null)
        {
            // Report analysis failed
            var diagnostic = Diagnostic.Create(
                new DiagnosticDescriptor(
                    "MOGEN002", 
                    "Entity analysis failed", 
                    $"Failed to analyze entity {entitySymbol.Name}", 
                    "Monica.Generators", 
                    DiagnosticSeverity.Warning, 
                    isEnabledByDefault: true),
                Location.None);
            
            context.ReportDiagnostic(diagnostic);
            return;
        }

        var properties = new PropertyFlattener().FlattenProperties(analysisResult);
        var source = new CodeBuilder().BuildChangeItemDataClass(entityInfo, properties);
        context.AddSource($"{entityInfo.Namespace}.{entityInfo.ClassName}.g.cs", source);
    }

    /// <summary>
    /// Check whether the type implements the specified interface.
    /// </summary>
    private static bool ImplementsInterface(INamedTypeSymbol type, INamedTypeSymbol interfaceSymbol)
    {
        return type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, interfaceSymbol));
    }


    private static T GetAttributeArgumentValue<T>(AttributeData? attribute, string parameterName)
    {
        var value = attribute?.NamedArguments.FirstOrDefault(pair => pair.Key == parameterName).Value.Value;
        return value is null ? default! : (T)value;
    }

}

/// <summary>
/// Entity generation information
/// </summary>
internal class EntityGenerationInfo(
    INamedTypeSymbol entitySymbol,
    string? customNamespace,
    string? customClassName,
    bool includeDebugInfo)
    : IEquatable<EntityGenerationInfo>
{
    public INamedTypeSymbol EntitySymbol { get; } = entitySymbol;
    public string Namespace { get; } = customNamespace ?? entitySymbol.ContainingNamespace.ToDisplayString();
    public string ClassName { get; } = customClassName ?? $"{entitySymbol.Name}ChangeDataGen";
    public bool IncludeDebugInfo { get; } = includeDebugInfo;

    public bool Equals(EntityGenerationInfo? other)
    {
        if (other == null) return false;
        return SymbolEqualityComparer.Default.Equals(EntitySymbol, other.EntitySymbol);
    }

    public override bool Equals(object? obj)
    {
        return Equals(obj as EntityGenerationInfo);
    }

    public override int GetHashCode()
    {
        return SymbolEqualityComparer.Default.GetHashCode(EntitySymbol);
    }
}
