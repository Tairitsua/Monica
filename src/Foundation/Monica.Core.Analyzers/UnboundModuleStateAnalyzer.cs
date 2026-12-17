using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Monica.Core.Analyzers;

/// <summary>Reports direct use of unbound module state in constructors and dependency descriptions.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnboundModuleStateAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor _rule = new("MO2001", "Unbound module state access",
        "Move access to '{0}' out of the module constructor or Describe and into a phase after option finalization",
        "Composition", DiagnosticSeverity.Error, isEnabledByDefault: true);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [_rule];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (start.Compilation.GetAbstraction("MonicaModule") is not { } module)
                return;

            var descriptor = start.Compilation.GetAbstraction("ModuleDescriptor");
            var members = module.GetMembers()
                .Where(m => m.Name is "Application" or "Logger" or "ModuleKey" or "UseCompositionLoggerFactory"
                    or "GetOptions" or "TryGetOptions" or "IsModuleRegistered" or "ScheduleStartupWork")
                .ToImmutableHashSet(SymbolEqualityComparer.Default);
            if (start.Compilation.GetAbstraction("MonicaModule`1") is { } typedModule)
                members = members.Union(typedModule.GetMembers("Option"));

            start.RegisterOperationBlockStartAction(block =>
            {
                if (block.OwningSymbol is not IMethodSymbol method || !IsBeforeBinding(method, module, descriptor))
                    return;

                block.RegisterOperationAction(c =>
                {
                    var (instance, member) = c.Operation switch
                    {
                        IPropertyReferenceOperation property => (property.Instance, property.Member),
                        IInvocationOperation call => (call.Instance, call.TargetMethod),
                        _ => (null, null)
                    };
                    if (instance is not IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance }
                        || member is null || !members.Contains(member.OriginalDefinition))
                        return;

                    for (var parent = c.Operation.Parent; parent is not null; parent = parent.Parent)
                        if (parent is INameOfOperation or IAnonymousFunctionOperation or ILocalFunctionOperation)
                            return;

                    c.ReportDiagnostic(Diagnostic.Create(_rule, c.Operation.Syntax.GetLocation(), member.Name));
                }, OperationKind.PropertyReference, OperationKind.Invocation);
            });
        });
    }

    private static bool IsBeforeBinding(IMethodSymbol method, INamedTypeSymbol module, INamedTypeSymbol? descriptor)
    {
        if (method is { IsOverride: true, Name: "Describe", Parameters.Length: 1 })
            return SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, descriptor)
                && SymbolEqualityComparer.Default.Equals(method.BaseDefinition().ContainingType, module);

        if (method is { MethodKind: MethodKind.Constructor, IsStatic: false })
            for (var type = method.ContainingType.BaseType; type is not null; type = type.BaseType)
                if (SymbolEqualityComparer.Default.Equals(type, module))
                    return true;

        return false;
    }
}
