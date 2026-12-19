using System.Linq.Expressions;

namespace Monica.ModelQuery.Models;

/// <summary>A validated projection shared by queries for the same model and host.</summary>
/// <typeparam name="TModel">The source model described by the host's field metadata.</typeparam>
public sealed class FieldProjection<TModel> where TModel : class
{
    internal FieldProjection(IReadOnlyList<QueryField> fields, LambdaExpression selector)
    {
        Fields = fields;
        Selector = selector;
    }

    /// <summary>Gets the resolved fields in projection order.</summary>
    public IReadOnlyList<QueryField> Fields { get; }

    /// <summary>Gets the selector from the model to the generated row type for composing larger queries.</summary>
    public LambdaExpression Selector { get; }

    /// <summary>Applies the selector without enumerating the query or switching query providers.</summary>
    public IQueryable Apply(IQueryable<TModel> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Provider.CreateQuery(Expression.Call(typeof(Queryable), nameof(Queryable.Select),
            [typeof(TModel), Selector.ReturnType], source.Expression, Expression.Quote(Selector)));
    }
}
