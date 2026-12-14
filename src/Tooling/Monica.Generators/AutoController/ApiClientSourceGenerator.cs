using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Monica.Generators.AutoController.Constants;
using Monica.Generators.AutoController.Diagnostics;
using Monica.Generators.AutoController.Generators;
using Monica.Generators.AutoController.Helpers;
using Monica.Generators.AutoController.Models;

namespace Monica.Generators.AutoController;

/// <summary>
/// Generates API contracts and transport clients directly from attributed published request declarations.
/// </summary>
[Generator]
public sealed class ApiClientSourceGenerator : IIncrementalGenerator
{
    internal const string ENDPOINT_ANALYSIS_STEP = "OperationContractAnalysis";
    internal const string ENDPOINT_COLLECTION_STEP = "OperationContractCollection";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var http = Analyze(GeneratorConstants.HTTP_ENDPOINT_ATTRIBUTE);
        var operations = Analyze(GeneratorConstants.APPLICATION_OPERATION_ATTRIBUTE);
        var endpointCollection = http.Collect().Combine(operations.Collect())
            .Select(static (pair, _) => pair.Left.AddRange(pair.Right))
            .WithTrackingName(ENDPOINT_COLLECTION_STEP);

        IncrementalValuesProvider<AnalysisSnapshot<OperationContract>> Analyze(string attribute) =>
            context.SyntaxProvider.ForAttributeWithMetadataName(attribute,
                    static (node, _) => node is TypeDeclarationSyntax,
                    static (attributeContext, cancellationToken) => AnalyzeEndpoint(attributeContext, cancellationToken))
                .WithTrackingName(ENDPOINT_ANALYSIS_STEP);

        context.RegisterSourceOutput(
            endpointCollection,
            static (productionContext, analyses) => Emit(productionContext, analyses));

        context.RegisterSourceOutput(context.CompilationProvider.Select(static (compilation, cancellationToken) =>
            HostGenerationReader.Clients(compilation, cancellationToken)), static (productionContext, analysis) =>
        {
            foreach (var diagnostic in analysis.Diagnostics) productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
            if (analysis.Configuration is { } config && analysis.Diagnostics.Count == 0)
                ApiClientCodeGenerator.Generate(productionContext, analysis.Endpoints, config, generateInterfaces: false);
        });
    }

    private static AnalysisSnapshot<OperationContract> AnalyzeEndpoint(
        GeneratorAttributeSyntaxContext attributeContext,
        System.Threading.CancellationToken cancellationToken)
    {
        var fallbackLocation = attributeContext.TargetNode.GetLocation();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attributeContext.TargetSymbol is not INamedTypeSymbol request)
            {
                return new AnalysisSnapshot<OperationContract>(null);
            }

            if (attributeContext.Attributes[0].AttributeClass?.ToDisplayString() == GeneratorConstants.HTTP_ENDPOINT_ATTRIBUTE &&
                request.GetAttributes().Any(static attribute => attribute.AttributeClass?.ToDisplayString() == GeneratorConstants.APPLICATION_OPERATION_ATTRIBUTE))
                return new AnalysisSnapshot<OperationContract>(null);

            return OperationContractFactory.Create(
                request,
                attributeContext.Attributes[0],
                request.ContainingAssembly,
                fallbackLocation,
                publishedOnly: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new AnalysisSnapshot<OperationContract>(
                null,
                new[]
                {
                    DiagnosticSnapshot.Create(
                        DiagnosticDescriptors.GenerationFailure,
                        fallbackLocation,
                        exception.ToString())
                });
        }
    }

    private static void Emit(
        SourceProductionContext context,
        System.Collections.Immutable.ImmutableArray<AnalysisSnapshot<OperationContract>> analyses)
    {
        try
        {
            foreach (var diagnostic in analyses.SelectMany(static analysis => analysis.Diagnostics))
            {
                context.ReportDiagnostic(diagnostic.ToDiagnostic());
            }

            var endpoints = analyses
                .Select(static analysis => analysis.Value)
                .Where(static endpoint => endpoint is not null)
                .Select(static endpoint => endpoint!)
                .ToArray();
            if (endpoints.Length > 0)
            {
                ApiClientCodeGenerator.Generate(context, endpoints, endpoints[0].Configuration);
            }
        }
        catch (Exception exception)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.GenerationFailure,
                Location.None,
                exception.ToString()));
        }
    }
}
