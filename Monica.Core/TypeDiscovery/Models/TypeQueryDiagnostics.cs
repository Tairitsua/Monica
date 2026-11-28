using System.Collections.Immutable;
using Monica.Core.Modularity.Diagnostics.Models;

namespace Monica.Core.TypeDiscovery.Models;

internal static class TypeQueryDiagnostics
{
    internal static TypeDiscoveryQueryCriteria Describe(TypeQuery query) => query switch
    {
        ConstantTypeQuery constant => new(constant.Value ? TypeDiscoveryCriterionKind.All : TypeDiscoveryCriterionKind.None),
        ClassificationTypeQuery classification => new(classification.Classification == TypeClassification.ClosedClass
            ? TypeDiscoveryCriterionKind.ClosedClass : TypeDiscoveryCriterionKind.ConcreteClass),
        RelatedTypeQuery related => WithType(related.Relation == RelatedTypeRelation.AssignableTo
            ? TypeDiscoveryCriterionKind.AssignableTo : TypeDiscoveryCriterionKind.SubclassOf, related.TargetType),
        AttributeTypeQuery attribute => WithType(attribute.Inherit
            ? TypeDiscoveryCriterionKind.InheritedAttribute : TypeDiscoveryCriterionKind.DeclaredAttribute, attribute.AttributeType),
        OpenGenericInterfaceTypeQuery openGeneric => WithType(TypeDiscoveryCriterionKind.OpenGenericInterface, openGeneric.OpenGenericInterface),
        NotTypeQuery negated => new(TypeDiscoveryCriterionKind.Negated) { Operands = [Describe(negated.Operand)] },
        CompositeTypeQuery combined => new(combined.Operator == CompositeOperator.All
            ? TypeDiscoveryCriterionKind.Conjunction : TypeDiscoveryCriterionKind.Disjunction)
        {
            Operands = combined.Operands.Select(Describe).ToImmutableArray()
        },
        _ => throw new InvalidOperationException($"Unsupported structural discovery query '{query.GetType().Name}'.")
    };

    private static TypeDiscoveryQueryCriteria WithType(TypeDiscoveryCriterionKind kind, Type type) =>
        new(kind) { TypeName = type.FullName ?? type.Name };
}
