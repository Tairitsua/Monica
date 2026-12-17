using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Monica.ModelQuery.Abstractions;

namespace Monica.Repository.Queries.Services;

internal sealed class EntityFrameworkCoreLikeExpressionTranslator : IModelQueryLikeExpressionTranslator
{
    public Expression? Translate(IQueryProvider provider, Expression member, ConstantExpression pattern) =>
        provider is IAsyncQueryProvider
            ? Expression.Call(typeof(DbFunctionsExtensions), nameof(DbFunctionsExtensions.Like), Type.EmptyTypes,
                Expression.Property(null, typeof(EF), nameof(EF.Functions)), member, pattern)
            : null;
}
