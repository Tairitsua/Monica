using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Monica.Generators.AutoController.Constants;

namespace Monica.Generators.AutoController.Diagnostics;

/// <summary>Reports application access to request handlers and the framework mediator.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RequestHandlerDependencyAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [DiagnosticDescriptors.DirectHandlerDependency, DiagnosticDescriptors.MediatorApiBypass];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var handler = start.Compilation.GetTypeByMetadataName("Monica.Core.Mediator.IRequestHandler`2");
            var mediator = start.Compilation.GetTypeByMetadataName("Monica.Core.Mediator.IMediator");
            if (handler is null || mediator is null) return;
            var send = mediator.GetMembers("Send").OfType<IMethodSymbol>().Single();

            start.RegisterSymbolAction(symbolContext =>
            {
                var method = (IMethodSymbol)symbolContext.Symbol;
                if (method.IsImplicitlyDeclared || method.MethodKind == MethodKind.AnonymousFunction) return;
                foreach (var parameter in method.Parameters)
                {
                    if (method.MethodKind == MethodKind.Constructor || IsInjected(parameter) ||
                        method.MethodKind == MethodKind.Ordinary && SymbolEqualityComparer.Default.Equals(parameter.Type, mediator))
                        ReportDependency(symbolContext, parameter, parameter.Type, handler, mediator);
                }
            }, SymbolKind.Method);

            start.RegisterSymbolAction(symbolContext =>
            {
                var property = (IPropertySymbol)symbolContext.Symbol;
                if (IsInjected(property))
                    ReportDependency(symbolContext, property, property.Type, handler, mediator);
            }, SymbolKind.Property);

            // Minimal API delegates can infer service binding without [FromServices].
            start.RegisterOperationAction(ctx =>
            {
                var lambda = (IAnonymousFunctionOperation)ctx.Operation;
                foreach (var parameter in lambda.Symbol.Parameters)
                {
                    if (SymbolEqualityComparer.Default.Equals(parameter.Type, mediator))
                        ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.MediatorApiBypass,
                            parameter.Locations.FirstOrDefault(), mediator.Name));
                }
            }, OperationKind.AnonymousFunction);

            start.RegisterOperationAction(ctx =>
            {
                var invocation = (IInvocationOperation)ctx.Operation;
                if (invocation.TargetMethod.Name == send.Name)
                    AnalyzeDispatch(ctx, invocation.TargetMethod, send);
                else
                    AnalyzeServiceLookup(ctx, invocation, handler, mediator);
            }, OperationKind.Invocation);
            start.RegisterOperationAction(ctx =>
                AnalyzeDispatch(ctx, ((IMethodReferenceOperation)ctx.Operation).Method, send), OperationKind.MethodReference);
        });
    }

    private static void AnalyzeDispatch(OperationAnalysisContext context, IMethodSymbol method, IMethodSymbol send)
    {
        if (method.Name != send.Name) return;
        if (!SymbolEqualityComparer.Default.Equals(method.OriginalDefinition, send) &&
            !SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(send),
                method.OriginalDefinition)) return;
        if (IsGeneratedReceiver(context.IsGeneratedCode, context.ContainingSymbol)) return;
        context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.MediatorApiBypass,
            context.Operation.Syntax.GetLocation(), method.Name));
    }

    private static bool IsGeneratedReceiver(bool generated, ISymbol symbol) =>
        generated && symbol.ContainingType is { } type &&
        type.ContainingNamespace.ToDisplayString() == GeneratorConstants.GENERATED_CONTROLLER_NAMESPACE &&
        type.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() ==
            "Monica.Core.Execution.Mvc.MediatedControllerAttribute");

    private static void AnalyzeServiceLookup(OperationAnalysisContext context, IInvocationOperation invocation,
        INamedTypeSymbol handler, INamedTypeSymbol mediator)
    {
        var method = invocation.TargetMethod;
        if (method.Name is not ("GetService" or "GetRequiredService" or "GetServices" or
            "GetKeyedService" or "GetRequiredKeyedService" or "GetKeyedServices" or "GetServiceOrCreateInstance")) return;

        if (method.ContainingType.ToDisplayString() is not ("System.IServiceProvider" or
            "Microsoft.Extensions.DependencyInjection.ServiceProvider" or
            "Microsoft.Extensions.DependencyInjection.ActivatorUtilities" or
            "Monica.Core.DependencyInjection.Services.CachedServiceProvider" or
            "Microsoft.Extensions.DependencyInjection.IKeyedServiceProvider" or
            "Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions" or
            "Microsoft.Extensions.DependencyInjection.ServiceProviderKeyedServiceExtensions")) return;

        var serviceType = method.TypeArguments.FirstOrDefault();
        if (serviceType is null)
        {
            var argument = invocation.Arguments.FirstOrDefault(arg => arg.Parameter?.Name is "serviceType" or "type");
            serviceType = (argument?.Value as ITypeOfOperation)?.TypeOperand;
        }
        var dependency = GetDependencyType(serviceType);
        var diagnostic = GetDependencyDiagnostic(dependency, handler, mediator);
        if (diagnostic is not null)
            context.ReportDiagnostic(Diagnostic.Create(diagnostic, invocation.Syntax.GetLocation(), dependency!.Name));
    }

    private static bool IsInjected(ISymbol symbol) =>
        symbol.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() is
            "Microsoft.AspNetCore.Components.InjectAttribute" or "Microsoft.AspNetCore.Mvc.FromServicesAttribute" or
            "Microsoft.Extensions.DependencyInjection.FromKeyedServicesAttribute");

    private static void ReportDependency(SymbolAnalysisContext context, ISymbol symbol, ITypeSymbol service,
        INamedTypeSymbol handler, INamedTypeSymbol mediator)
    {
        var dependency = GetDependencyType(service);
        var diagnostic = GetDependencyDiagnostic(dependency, handler, mediator);
        if (diagnostic is null || diagnostic == DiagnosticDescriptors.MediatorApiBypass &&
            IsGeneratedReceiver(context.IsGeneratedCode, context.Symbol)) return;
        context.ReportDiagnostic(Diagnostic.Create(diagnostic, symbol.Locations.FirstOrDefault(), dependency!.Name));
    }

    private static INamedTypeSymbol? GetDependencyType(ITypeSymbol? service)
    {
        if (service is not INamedTypeSymbol type) return null;
        if (type.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T &&
            type.TypeArguments[0] is INamedTypeSymbol element)
            return element;
        return type;
    }

    private static DiagnosticDescriptor? GetDependencyDiagnostic(INamedTypeSymbol? type, INamedTypeSymbol handler,
        INamedTypeSymbol mediator)
    {
        if (type is null) return null;
        if (SymbolEqualityComparer.Default.Equals(type, mediator) ||
            type.AllInterfaces.Contains(mediator, SymbolEqualityComparer.Default))
            return DiagnosticDescriptors.MediatorApiBypass;
        return SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, handler) ||
               type.AllInterfaces.Any(contract => SymbolEqualityComparer.Default.Equals(contract.OriginalDefinition, handler))
            ? DiagnosticDescriptors.DirectHandlerDependency
            : null;
    }
}
