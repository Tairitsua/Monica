using System.Collections.Immutable;

namespace Monica.Core.Modularity.Diagnostics.Models;

/// <summary>Describes one compiler query condition without retaining CLR reflection objects.</summary>
public sealed record TypeDiscoveryQueryCriteria(TypeDiscoveryCriterionKind Kind)
{
    /// <summary>Gets the target CLR type name when the criterion is type-based.</summary>
    public string? TypeName { get; init; }

    /// <summary>Gets the operands of a combined or negated condition in compiler order.</summary>
    public ImmutableArray<TypeDiscoveryQueryCriteria> Operands { get; init; } = [];
}

/// <summary>Identifies a structural type-discovery condition for diagnostic presentation.</summary>
public enum TypeDiscoveryCriterionKind
{
    /// <summary>Matches every discovered business type.</summary>
    All,
    /// <summary>Matches no discovered business types.</summary>
    None,
    /// <summary>Requires a non-abstract class.</summary>
    ConcreteClass,
    /// <summary>Requires a non-abstract class without unbound generic parameters.</summary>
    ClosedClass,
    /// <summary>Requires assignability to the target CLR type.</summary>
    AssignableTo,
    /// <summary>Requires deriving from the target CLR class.</summary>
    SubclassOf,
    /// <summary>Requires a directly declared attribute.</summary>
    DeclaredAttribute,
    /// <summary>Requires a declared or inherited attribute.</summary>
    InheritedAttribute,
    /// <summary>Requires an implementation of the target open generic interface.</summary>
    OpenGenericInterface,
    /// <summary>Negates its single operand.</summary>
    Negated,
    /// <summary>Requires every operand.</summary>
    Conjunction,
    /// <summary>Requires at least one operand.</summary>
    Disjunction,
}
