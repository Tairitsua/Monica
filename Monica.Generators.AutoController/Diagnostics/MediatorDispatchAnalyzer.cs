using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Monica.Generators.AutoController.Helpers;

namespace Monica.Generators.AutoController.Diagnostics;

/// <summary>Restricts application mediator calls to unpublished requests inside their owning domain.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MediatorDispatchAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [DiagnosticDescriptors.MediatorApiBypass];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        // Generated receivers perform the final inbound dispatch after application API routing.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var mediator = start.Compilation.GetTypeByMetadataName("Monica.Core.Mediator.IMediator");
            if (mediator?.GetMembers("Send").OfType<IMethodSymbol>().SingleOrDefault() is not { } send) return;
            var callerDomain = ApplicationHostModelReader.GetOwningDomain(start.Compilation.Assembly);
            start.RegisterOperationAction(ctx =>
            {
                var invocation = (IInvocationOperation)ctx.Operation;
                if (!IsMediatorSend(invocation.TargetMethod, send)) return;
                var request = invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0)?.Value;
                while (request is IConversionOperation { IsImplicit: true, OperatorMethod: null } conversion)
                    request = conversion.Operand;

                if (RequiresDomainApi(request?.Type, callerDomain))
                    Report(ctx, request?.Type?.Name ?? send.Name);
            }, OperationKind.Invocation);

            start.RegisterOperationAction(ctx =>
            {
                var reference = (IMethodReferenceOperation)ctx.Operation;
                if (IsMediatorSend(reference.Method, send)) Report(ctx, send.Name);
            }, OperationKind.MethodReference);
        });
    }

    private static bool IsMediatorSend(IMethodSymbol method, IMethodSymbol send) =>
        method.Name == send.Name && (SymbolEqualityComparer.Default.Equals(method.OriginalDefinition, send) ||
            SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(send),
                method.OriginalDefinition));

    private static bool RequiresDomainApi(ITypeSymbol? request, string? callerDomain)
    {
        if (request is not INamedTypeSymbol type) return true;
        var publishedDomain = EndpointModelFactory.GetPublishedDomain(type);
        if (publishedDomain is not null && EndpointModelFactory.GetEndpointAttribute(type) is not null) return true;
        var owner = publishedDomain ?? ApplicationHostModelReader.GetOwningDomain(type.ContainingAssembly);
        // Shared caller code must not erase the request to IRequest<T> to dispatch on behalf of another domain.
        return owner != callerDomain || (owner is null && type.TypeKind == TypeKind.Interface);
    }

    private static void Report(OperationAnalysisContext context, string request) =>
        context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.MediatorApiBypass,
            context.Operation.Syntax.GetLocation(), request));
}
