using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Monica.Generators.Messaging;

/// <summary>Detects instance-local SignalR selection in competing distributed event handlers.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SignalRLocalDeliveryAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor LocalDelivery = new("MO3001", "Local SignalR delivery requires per-instance events",
        "Mark '{0}' with [ReceiveOnEachInstance] to select local connections, or target known recipients via Clients",
        "Messaging", DiagnosticSeverity.Warning, true);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [LocalDelivery];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            var hub = start.Compilation.GetTypeByMetadataName("Monica.SignalR.Abstractions.ISignalRHubOperator`2");
            var marker = start.Compilation.GetTypeByMetadataName("Monica.EventBus.Annotations.ReceiveOnEachInstanceAttribute");
            if (hub is null || marker is null) return;

            const string handlers = "Monica.EventBus.Abstractions.Handlers.";
            var single = start.Compilation.GetTypeByMetadataName(handlers + "IDistributedEventHandler`1");
            var batch = start.Compilation.GetTypeByMetadataName(handlers + "IDistributedBatchEventHandler`1");
            var comparer = SymbolEqualityComparer.Default;
            start.RegisterOperationAction(c =>
            {
                var reference = (IPropertyReferenceOperation)c.Operation;
                if (reference.Property.Name != "Local" || reference.IsImplicit) return;

                var owner = reference.Property.ContainingType;
                if (!comparer.Equals(owner.OriginalDefinition, hub)
                    && !owner.AllInterfaces.Any(i => comparer.Equals(i.OriginalDefinition, hub))) return;

                var handler = c.ContainingSymbol.ContainingType;
                if (handler is null || !handler.AllInterfaces.Any(i =>
                        comparer.Equals(i.OriginalDefinition, single) || comparer.Equals(i.OriginalDefinition, batch))) return;

                for (var type = handler; type != null; type = type.BaseType)
                {
                    if (type.GetAttributes().Any(a => comparer.Equals(a.AttributeClass, marker))) return;
                }

                c.ReportDiagnostic(Diagnostic.Create(LocalDelivery, reference.Syntax.GetLocation(), handler.Name));
            }, OperationKind.PropertyReference);
        });
    }
}
