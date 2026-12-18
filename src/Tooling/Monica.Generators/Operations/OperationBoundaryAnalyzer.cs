using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Monica.Generators.Operations;

/// <summary>Forbids direct activation and method calls that would skip the application pipeline.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class OperationBoundaryAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Bypass = new("MO1003", "Operation pipeline bypass",
        "Use the application contract instead of directly activating or calling '{0}'", "Operations", DiagnosticSeverity.Error, true);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Bypass];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (start.Compilation.GetTypeByMetadataName(Symbols.Annotations + "ApplicationContractAttribute") == null ||
                start.Compilation.ReferencedAssemblyNames.Any(r => r.Name is "xunit.v3.core" or "xunit.core" or "nunit.framework" or "Microsoft.VisualStudio.TestPlatform.TestFramework"))
                return;
            start.RegisterSymbolAction(c =>
            {
                var parameter = (IParameterSymbol)c.Symbol;
                if (parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor } && IsDependency(parameter.Type))
                    c.ReportDiagnostic(Diagnostic.Create(Bypass, parameter.Locations[0], parameter.Type.ToDisplayString()));
            }, SymbolKind.Parameter);
            start.RegisterOperationAction(c =>
            {
                var target = c.Operation switch
                {
                    IObjectCreationOperation creation when IsTarget(creation.Type) => (ISymbol?)creation.Type,
                    IInvocationOperation call when IsEntry(call.TargetMethod) || IsResolution(call) => call.TargetMethod,
                    IMethodReferenceOperation reference when IsEntry(reference.Method) => reference.Method,
                    _ => null
                };
                if (target != null)
                    c.ReportDiagnostic(Diagnostic.Create(Bypass, c.Operation.Syntax.GetLocation(), target.ToDisplayString()));
            }, OperationKind.ObjectCreation, OperationKind.Invocation, OperationKind.MethodReference);
        });
    }

    private static bool IsResolution(IInvocationOperation call)
    {
        var method = call.TargetMethod;
        return method.Name is "GetService" or "GetRequiredService" or "GetKeyedService" or "GetRequiredKeyedService"
                or "GetServices" or "GetKeyedServices" or "CreateInstance" or "GetServiceOrCreateInstance" &&
            (method.TypeArguments.Any(IsDependency) ||
             call.Arguments.Any(a => a.Value is ITypeOfOperation value && IsDependency(value.TypeOperand)));
    }

    private static bool IsEntry(IMethodSymbol method) =>
        method is { IsStatic: false, DeclaredAccessibility: Accessibility.Public, MethodKind: MethodKind.Ordinary }
        && IsTarget(method.ContainingType);

    private static bool IsDependency(ITypeSymbol type) =>
        IsTarget(type) || type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Collections_Generic_IEnumerable_T } enumerable &&
        IsTarget(enumerable.TypeArguments[0]);

    private static bool IsTarget(ITypeSymbol? type) => type is INamedTypeSymbol { TypeKind: TypeKind.Class } named &&
        named.ApplicationServiceBase() != null;
}
