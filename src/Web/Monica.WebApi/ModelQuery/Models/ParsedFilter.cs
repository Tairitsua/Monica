using System.Collections;
using System.Linq.Expressions;
using Monica.WebApi.ModelQuery.Abstractions;

namespace Monica.WebApi.ModelQuery.Models;

/// <summary>
/// A parsed model filter reusable for queryable and in-memory execution through services in its originating host.
/// Parse it again when using a different host, whose model metadata may differ.
/// </summary>
/// <typeparam name="TModel">The model type whose host-owned metadata was used for parsing.</typeparam>
public sealed class ParsedFilter<TModel> where TModel : class
{
    internal ParsedFilter(IModelQuerySnapshot<TModel> snapshot, string expression, FilterNode root,
        IEnumerable<QueryField> referencedFields)
    {
        Snapshot = snapshot;
        Expression = expression;
        Root = root;
        ReferencedFields = Array.AsReadOnly(referencedFields.Distinct().ToArray());
    }
    internal IModelQuerySnapshot<TModel> Snapshot { get; }
    internal string Expression { get; }
    internal FilterNode Root { get; }
    /// <summary>The immutable field metadata referenced by this filter, in first-occurrence order.</summary>
    public IReadOnlyList<QueryField> ReferencedFields { get; }
}

internal abstract record FilterNode;

internal sealed record FilterBinaryNode(ExpressionType Operator, FilterNode Left, FilterNode Right) : FilterNode;

internal sealed record FilterNotNode(FilterNode Operand) : FilterNode;

internal sealed record FilterConditionNode : FilterNode
{
    private readonly object? _convertedValue;

    internal FilterConditionNode(FieldToken token)
    {
        Field = token.FieldInfo!;
        Conditions = token.Conditions;
        Features = token.Features;
        _convertedValue = CopyConvertedValue(token.ConvertedValue);
    }

    internal QueryField Field { get; }
    internal EFieldConditions Conditions { get; }
    internal EFieldConditionFeatures Features { get; }

    // Lists are captured at parse time and copied again for every execution. A caller inspecting
    // an expression tree must not be able to mutate the parsed filter's values.
    internal object? CopyConvertedValue() => CopyConvertedValue(_convertedValue);

    private static object? CopyConvertedValue(object? value)
    {
        if (value is Array array) return array.Clone();
        if (value is not IList list) return value;
        var copy = (IList)Activator.CreateInstance(value.GetType())!;
        foreach (var item in list) copy.Add(item);
        return copy;
    }
}
