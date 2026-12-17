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
                if (parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor } && IsTarget(parameter.Type))
                    c.ReportDiagnostic(Diagnostic.Create(Bypass, parameter.Locations[0], parameter.Type.ToDisplayString()));
            }, SymbolKind.Parameter);
            start.RegisterOperationAction(c =>
            {
                var operation = c.Operation;
                if (operation is IObjectCreationOperation creation && IsTarget(creation.Type))
                    c.ReportDiagnostic(Diagnostic.Create(Bypass, operation.Syntax.GetLocation(), creation.Type!.ToDisplayString()));
                if (operation is not IInvocationOperation call) return;
                var method = call.TargetMethod;
                if (method.Name is "GetService" or "GetRequiredService" or "GetKeyedService" or "GetRequiredKeyedService" or "GetServices"
                    && (method.TypeArguments.Any(IsTarget) || call.Arguments.Any(a => a.Value is ITypeOfOperation value && IsTarget(value.TypeOperand))))
                {
                    c.ReportDiagnostic(Diagnostic.Create(Bypass, call.Syntax.GetLocation(), method.ToDisplayString()));
                    return;
                }
                var type = method.ContainingType;
                if (type.TypeKind != TypeKind.Class || !IsTarget(type)) return;
                if (method.IsOperation() || type.AllInterfaces.Where(t => t.Attr("ApplicationContract") != null)
                    .SelectMany(Symbols.Methods).Any(m => SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(m), method)))
                    c.ReportDiagnostic(Diagnostic.Create(Bypass, call.Syntax.GetLocation(), method.ToDisplayString()));
            }, OperationKind.ObjectCreation, OperationKind.Invocation);
        });
    }

    private static bool IsTarget(ITypeSymbol? type) => type is INamedTypeSymbol { TypeKind: TypeKind.Class } named &&
        (named.Attr("OperationGroup") != null || named.AllInterfaces.Any(t => t.Attr("ApplicationContract") != null));
}
