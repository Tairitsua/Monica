using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Monica.Core.Analyzers;

/// <summary>Rejects async void lifecycle methods and callbacks supplied to synchronous composition APIs.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SynchronousCompositionAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor _rule = new("MO2002", "Asynchronous callback in synchronous composition",
        "Keep '{0}' synchronous and move asynchronous work to a hosted service or runtime operation",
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
            var compilation = start.Compilation;
            if (compilation.GetAbstraction("MonicaModule") is not { } module)
                return;

            var typedModule = compilation.GetAbstraction("MonicaModule`1");
            var application = compilation.GetAbstraction("IApplicationCompositionModule");
            var builder = compilation.GetAbstraction("IMonicaBuilder");
            var registration = compilation.GetAbstraction("ModuleRegistration`2");
            var options = compilation.GetAbstraction("IModuleOptions");
            var descriptor = compilation.GetAbstraction("ModuleDescriptor");
            var discovery = compilation.GetAbstraction("TypeDiscoveryPlan`1");
            var host = compilation.GetTypeByMetadataName("Monica.Core.Modularity.Extensions.MonicaHostBuilderExtensions");
            var console = compilation.GetTypeByMetadataName("Monica.Modules.ModuleUIConsoleOption");
            var symbols = SymbolEqualityComparer.Default;

            start.RegisterSymbolAction(c =>
            {
                if (c.Symbol is not IMethodSymbol { IsAsync: true, ReturnsVoid: true } method)
                    return;

                var definition = method.BaseDefinition();
                if (method.IsOverride && (symbols.Equals(definition.ContainingType, module)
                        || symbols.Equals(definition.ContainingType, typedModule))
                    && definition.Name is "Describe" or "ValidateOptions" or "DeclareContracts" or "ConfigureBuilder"
                        or "ConfigureServices" or "DeclareTypeDiscovery" or "PostConfigureServices"
                        or "ConfigureApplicationBuilder" or "ConfigureEndpoints")
                {
                    c.ReportDiagnostic(Diagnostic.Create(_rule, method.Locations[0], method.Name));
                    return;
                }

                if (application is null)
                    return;

                foreach (var member in application.GetMembers())
                {
                    if (member.Name is "PrepareApplication" or "RegisterApplication"
                        && method.ContainingType.FindImplementationForInterfaceMember(member) is IMethodSymbol implementation
                        && symbols.Equals(implementation.BaseDefinition(), definition))
                    {
                        c.ReportDiagnostic(Diagnostic.Create(_rule, method.Locations[0], member.Name));
                        return;
                    }
                }
            }, SymbolKind.Method);

            start.RegisterOperationAction(c =>
            {
                var call = (IInvocationOperation)c.Operation;
                foreach (var argument in call.Arguments)
                {
                    if (argument.Parameter?.Type is not INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { ReturnsVoid: true } callback }
                        || AsyncTarget(argument.Value) is not { } target)
                        continue;

                    if (!IsCompositionCallback(call.TargetMethod, callback))
                        continue;

                    c.ReportDiagnostic(Diagnostic.Create(_rule, target.Syntax.GetLocation(), call.TargetMethod.Name));
                }
            }, OperationKind.Invocation);

            bool IsCompositionCallback(IMethodSymbol method, IMethodSymbol callback)
            {
                var definition = method.OriginalDefinition;
                var type = definition.ContainingType;
                if (symbols.Equals(type, builder) || symbols.Equals(type, registration)
                    || symbols.Equals(type, descriptor) || symbols.Equals(type, discovery)
                    || (definition.Name == "AddMonica" && symbols.Equals(type, host))
                    || (definition.Name == "ScheduleStartupWork" && symbols.Equals(type, module))
                    || (definition.Name == "UseEndpoints" && symbols.Equals(type, typedModule))
                    || (definition.Name == "ConfigureNavigation" && symbols.Equals(type, console)))
                    return true;

                // Roslyn represents extension blocks on a grouping type and classic receivers as parameter zero.
                var receiver = type.IsExtension ? type.ExtensionParameter?.Type
                    : definition.IsExtensionMethod ? definition.Parameters[0].Type : null;
                if (receiver is null || callback.Parameters.Length != 1 ||
                    !(symbols.Equals(receiver.OriginalDefinition, builder) || symbols.Equals(receiver.OriginalDefinition, registration)))
                    return false;

                // Extensions can also accept deferred event handlers. Only recognize module configuration delegates.
                var input = callback.Parameters[0].Type;
                return symbols.Equals(input.OriginalDefinition, registration) || symbols.Equals(input, builder)
                    || (options is not null && (symbols.Equals(input, options) || input.AllInterfaces.Contains(options, symbols)));
            }
        });
    }

    private static IOperation? AsyncTarget(IOperation value) => value switch
    {
        IConversionOperation { OperatorMethod: null } conversion => AsyncTarget(conversion.Operand),
        IDelegateCreationOperation creation => AsyncTarget(creation.Target),
        IAnonymousFunctionOperation { Symbol.IsAsync: true } => value,
        IMethodReferenceOperation { Method: { IsAsync: true, ReturnsVoid: true } } => value,
        _ => null
    };
}
