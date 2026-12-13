using System.Collections;
using System.Linq.Expressions;
using Monica.WebApi.ModelQuery.Abstractions;
using Monica.WebApi.ModelQuery.Exceptions;
using Monica.WebApi.ModelQuery.Models;
using Monica.WebApi.ModelQuery.Utils;

namespace Monica.WebApi.ModelQuery.Services;

internal sealed class ModelQueryFilterExpressionBuilder(ModelQueryExpressionOptions options, IQueryProvider? provider,
    IEnumerable<IModelQueryLikeExpressionTranslator> likeTranslators)
{
    private bool InMemory => provider is null or EnumerableQuery;

    public Expression<Func<TModel, bool>> Build<TModel>(FilterNode root)
    {
        var parameter = Expression.Parameter(typeof(TModel), "model");
        return Expression.Lambda<Func<TModel, bool>>(BuildNode(root, parameter), parameter);
    }

    private Expression BuildNode(FilterNode node, Expression model) => node switch
    {
        FilterBinaryNode binary => Expression.MakeBinary(binary.Operator, BuildNode(binary.Left, model), BuildNode(binary.Right, model)),
        FilterNotNode not => Expression.Not(BuildNode(not.Operand, model)),
        FilterConditionNode condition => BuildCondition(condition, model),
        _ => throw new InvalidOperationException("Unknown model query filter node.")
    };

    private Expression BuildCondition(FilterConditionNode token, Expression model)
    {
        var value = token.CopyConvertedValue();
        var field = token.Field;
        var navigation = field.NavigationProperties;
        var predicate = value is ResultJumpThisField ? Expression.Constant(false) : BuildPath(model, 0).Predicate;
        return (token.Features & EFieldConditionFeatures.Not) != 0 ? Expression.Not(predicate) : predicate;

        // A missing optional reference behaves like a null scalar leaf, but never like a matching
        // collection element. Carry that distinction out through each navigation segment.
        (Expression Predicate, bool MatchesMissingParent) BuildPath(Expression owner, int index)
        {
            if (navigation is null || index == navigation.Count)
            {
                var member = Expression.Property(owner, owner.Type.GetProperty(field.ReflectionName)!);
                return (field.TypeInfo.TypeFeatures & ETypeFeatures.IsCollection) != 0
                    ? (BuildAny(member, element => BuildLeaf(token, element, value).Predicate), false)
                    : BuildLeaf(token, member, value);
            }

            var segment = navigation[index];
            var property = Expression.Property(owner, owner.Type.GetProperty(segment.PropertyName)!);
            if (segment.IsCollection)
                return (BuildAny(property, element => BuildPath(element, index + 1).Predicate), false);

            var (inner, matchesMissing) = BuildPath(property, index + 1);
            if (InMemory && CanBeNull(property.Type))
            {
                inner = matchesMissing
                    ? Expression.OrElse(IsNull(property), inner)
                    : Expression.AndAlso(IsNotNull(property), inner);
            }
            return (inner, matchesMissing);
        }
    }

    private static Expression BuildAny(Expression collection, Func<Expression, Expression> predicate)
    {
        var enumerableType = collection.Type.IsGenericType && collection.Type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? collection.Type
            : collection.Type.GetInterfaces().First(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        var element = Expression.Parameter(enumerableType.GetGenericArguments()[0], "element");
        var any = Expression.Call(typeof(Enumerable), nameof(Enumerable.Any), [element.Type], collection,
            Expression.Lambda(predicate(element), element));
        return Expression.AndAlso(IsNotNull(collection), any);
    }

    private (Expression Predicate, bool MatchesMissingParent) BuildLeaf(FilterConditionNode token, Expression member, object? value)
    {
        if ((token.Features & EFieldConditionFeatures.Multi) != 0 && value is IList list)
            return (BuildMembership(member, list), false);

        if (token.Conditions == EFieldConditions.Is)
            return BuildNullTest(member, token.Field.TypeInfo.BasicType, value);

        if (token.Conditions == EFieldConditions.ExpLike)
        {
            if (member.Type != typeof(string) || value is not string text)
                throw new ModelQueryExpressionGenerationException("The explike condition requires a string field.",
                    $"Field: {token.Field.ReflectionName}; type: {member.Type}.");
            return (new ExpLikeParser(text, options, pattern => BuildLike(member, pattern)).Parse(), false);
        }

        var fuzzy = (token.Features & EFieldConditionFeatures.Fuzzy) != 0;
        var condition = token.Conditions;
        var basicType = token.Field.TypeInfo.BasicType;
        if (basicType == EBasicType.IsString)
        {
            return (fuzzy
                ? BuildLike(member, (string)value!)
                : BuildComparison(member, value, condition == EFieldConditions.Unequal ? condition : EFieldConditions.Equal), false);
        }

        if (fuzzy)
        {
            if (basicType == EBasicType.IsEnum || basicType == EBasicType.IsBoolean && value is bool)
                condition = EFieldConditions.Equal;
            else
                return (BuildScalarFuzzy(member, (string)value!), false);
        }

        if (basicType == EBasicType.IsBoolean && condition != EFieldConditions.Unequal)
            condition = EFieldConditions.Equal;
        return (BuildComparison(member, value, condition), false);
    }

    private static Expression BuildMembership(Expression member, IList list)
    {
        var elementType = Nullable.GetUnderlyingType(member.Type) ?? member.Type;
        var constant = Expression.Constant(list, list.GetType());
        var contains = list.GetType().GetMethod(nameof(List<int>.Contains), [elementType])!;
        if (elementType == member.Type) return Expression.Call(constant, contains, member);

        return Expression.AndAlso(Expression.Property(member, nameof(Nullable<int>.HasValue)),
            Expression.Call(constant, contains, Expression.Property(member, nameof(Nullable<int>.Value))));
    }

    private static (Expression Predicate, bool MatchesMissingParent) BuildNullTest(Expression member, EBasicType basicType, object? value)
    {
        var text = ((string?)value)?.Trim().ToLowerInvariant();
        var not = text?.StartsWith("not", StringComparison.Ordinal) == true;
        if (not) text = text![3..].TrimStart();

        if (text == "empty" && basicType == EBasicType.IsString)
        {
            var empty = Expression.Constant(string.Empty);
            return (not
                ? Expression.AndAlso(IsNotNull(member), Expression.NotEqual(member, empty))
                : Expression.OrElse(Expression.Equal(member, empty), IsNull(member)), !not);
        }

        if (text is "null" or "empty")
        {
            if (!CanBeNull(member.Type)) return (Expression.Constant(not), false);
            return (not ? IsNotNull(member) : IsNull(member), !not);
        }

        throw new ModelQueryExpressionGenerationException("The is condition must be null or empty, optionally prefixed with not.",
            $"Invalid is value: '{value}'.");
    }

    private Expression BuildLike(Expression member, string pattern)
    {
        var constant = Expression.Constant(pattern, typeof(string));
        if (InMemory)
            return Expression.Call(typeof(LinqToObjectFunctions), nameof(LinqToObjectFunctions.Like), Type.EmptyTypes, member, constant);

        foreach (var translator in likeTranslators)
            if (translator.Translate(provider!, member, constant) is { } expression)
                return expression;

        throw new ModelQueryExpressionGenerationException("The query provider does not support LIKE translation.",
            $"No {nameof(IModelQueryLikeExpressionTranslator)} matched {provider!.GetType().FullName}.");
    }

    private Expression BuildScalarFuzzy(Expression member, string value)
    {
        var text = Expression.Call(member, typeof(object).GetMethod(nameof(ToString), Type.EmptyTypes)!);
        var contains = Expression.Call(text, nameof(string.Contains), Type.EmptyTypes, Expression.Constant(value));
        return InMemory && CanBeNull(member.Type) ? Expression.AndAlso(IsNotNull(member), contains) : contains;
    }

    private static Expression BuildComparison(Expression member, object? value, EFieldConditions condition)
    {
        var operation = condition switch
        {
            EFieldConditions.Equal or EFieldConditions.In => ExpressionType.Equal,
            EFieldConditions.Unequal => ExpressionType.NotEqual,
            EFieldConditions.GreaterThan => ExpressionType.GreaterThan,
            EFieldConditions.GreaterThanOrEqual => ExpressionType.GreaterThanOrEqual,
            EFieldConditions.LessThan => ExpressionType.LessThan,
            EFieldConditions.LessThanOrEqual => ExpressionType.LessThanOrEqual,
            _ => throw new ModelQueryExpressionGenerationException("The field condition is not supported.", $"Condition: {condition}.")
        };
        var underlying = Nullable.GetUnderlyingType(member.Type);
        Expression constant = value is not null && underlying is not null
            ? Expression.Convert(Expression.Constant(value, underlying), member.Type)
            : Expression.Constant(value, member.Type);

        var scalarType = underlying ?? member.Type;
        if (scalarType.IsEnum && operation is not (ExpressionType.Equal or ExpressionType.NotEqual))
        {
            var numericType = Enum.GetUnderlyingType(scalarType);
            if (underlying is not null) numericType = typeof(Nullable<>).MakeGenericType(numericType);
            member = Expression.Convert(member, numericType);
            constant = Expression.Convert(constant, numericType);
        }
        return Expression.MakeBinary(operation, member, constant);
    }

    private static bool CanBeNull(Type type) => !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
    private static Expression IsNull(Expression member) => Expression.Equal(member, Expression.Constant(null, member.Type));
    private static Expression IsNotNull(Expression member) => Expression.NotEqual(member, Expression.Constant(null, member.Type));

    private sealed class ExpLikeParser(string text, ModelQueryExpressionOptions options, Func<string, Expression> like)
    {
        private int _position;

        public Expression Parse()
        {
            var node = ParseOr();
            if (!string.IsNullOrWhiteSpace(text[_position..])) throw InvalidSyntax();
            return node;
        }

        private Expression ParseOr()
        {
            var node = ParseAnd();
            while (Consume(options.ExpLikeOr)) node = Expression.OrElse(node, ParseAnd());
            return node;
        }

        private Expression ParseAnd()
        {
            var node = ParseUnary();
            while (Consume(options.ExpLikeAnd)) node = Expression.AndAlso(node, ParseUnary());
            return node;
        }

        private Expression ParseUnary()
        {
            if (Consume(options.ExpLikeNot)) return Expression.Not(ParseUnary());
            if (!Consume("(")) return ParseLiteral();
            var node = ParseOr();
            if (!Consume(")")) throw InvalidSyntax();
            return node;
        }

        private Expression ParseLiteral()
        {
            var start = _position;
            while (_position < text.Length && text[_position] is not ('(' or ')') &&
                   !Matches(_position, options.ExpLikeAnd) && !Matches(_position, options.ExpLikeOr) &&
                   !Matches(_position, options.ExpLikeNot))
                _position++;

            // Keep meaningful literal whitespace and existing wildcards, but reject an empty operand.
            var input = text[start.._position];
            if (string.IsNullOrWhiteSpace(input)) throw InvalidSyntax();
            return like(input.Contains(options.Fuzzy) ? input : $"%{input}%");
        }

        private bool Consume(string token)
        {
            var start = _position;
            if (!Matches(start, token))
            {
                while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
                if (!Matches(start, token)) return false;
            }
            _position = start + token.Length;
            return true;
        }

        private bool Matches(int position, string token) => token.Length > 0 && text.AsSpan(position).StartsWith(token, StringComparison.Ordinal);

        private ModelQueryExpressionGenerationException InvalidSyntax() => new("The explike condition has invalid syntax.",
            $"Expected a pattern or logical operator near position {_position} in '{text}'.");
    }
}
