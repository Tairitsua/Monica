using System.Linq.Expressions;

namespace Monica.WebApi.ModelQuery.Abstractions;

/// <summary>Translates string LIKE predicates for a remote LINQ provider without evaluating the query.</summary>
/// <remarks>Register implementations in the host's services. The first non-null translation wins.
/// In-memory sequences and LINQ-to-Objects queries never use remote translators.</remarks>
public interface IModelQueryLikeExpressionTranslator
{
    /// <summary>Returns a Boolean expression for this provider, or null if the provider is not supported.</summary>
    /// <param name="provider">The provider of the original source query.</param>
    /// <param name="member">The string field to match.</param>
    /// <param name="pattern">The normalized LIKE pattern, including any wildcards.</param>
    Expression? Translate(IQueryProvider provider, Expression member, ConstantExpression pattern);
}
