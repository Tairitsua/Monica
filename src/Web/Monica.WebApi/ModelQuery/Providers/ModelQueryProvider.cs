using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.WebApi.ModelQuery.Abstractions;
using Monica.WebApi.ModelQuery.Exceptions;
using Monica.WebApi.ModelQuery.Models;
using Monica.WebApi.ModelQuery.Services;
using Monica.Tool.Text;

namespace Monica.WebApi.ModelQuery.Providers;

internal sealed class ModelQueryProvider<TModel>(
    IModelQuerySnapshot<TModel> snapshot,
    IModelQueryExpressionTokenizer<TModel> tokenizer,
    IOptions<ModelQueryExpressionOptions> expressionOptions,
    IEnumerable<IModelQueryLikeExpressionTranslator> likeTranslators,
    IMonicaApplicationOptions applicationOptions,
    ILogger<ModelQueryProvider<TModel>> logger) : IModelQuery<TModel> where TModel : class
{
    public IReadOnlyList<QueryField> GetFields() => snapshot.GetFields();

    public FieldMatchResult MatchFields(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var fields = new List<QueryField>();
        var unmatched = new List<string>();
        foreach (var name in names)
        {
            var field = string.IsNullOrWhiteSpace(name) ? null : snapshot.GetField(name.Trim());
            if (field is null) unmatched.Add(name);
            else fields.Add(field);
        }
        return new FieldMatchResult(fields, unmatched);
    }

    public IReadOnlyList<QueryField> ResolveFields(FieldSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var matches = MatchFields(selection.Names);
        if (matches.UnmatchedNames.Count > 0)
            throw new ModelQueryNormalizationException($"Unknown model query fields: {string.Join(", ", matches.UnmatchedNames)}.",
                $"Unrecognized fields: {string.Join(", ", matches.UnmatchedNames)}.");
        var fields = selection.IsExclusion
            ? snapshot.GetFields().Except(matches.MatchedFields).ToArray()
            : matches.MatchedFields.Distinct().ToArray();
        if (fields.Length == 0)
            throw new ModelQueryNormalizationException("A field selection must contain at least one field.",
                "The selected model fields were empty.");
        return Array.AsReadOnly(fields);
    }

    public ParsedFilter<TModel> ParseFilter(string filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var context = tokenizer.Tokenize(filter);
        var root = new ModelQueryFilterParser(context).Parse();
        return new ParsedFilter<TModel>(snapshot, filter, root, context.Tokens.Select(token => token.FieldInfo!));
    }

    public Func<TModel, bool> CompileFilter(string filter) => CompileFilter(ParseFilter(filter));

    public Func<TModel, bool> CompileFilter(ParsedFilter<TModel> filter) => BuildFilter(filter, provider: null).Compile();

    public IQueryable<TModel> ApplyFilter(IQueryable<TModel> source, string filter) => ApplyFilter(source, ParseFilter(filter));

    public IQueryable<TModel> ApplyFilter(IQueryable<TModel> source, ParsedFilter<TModel> filter)
    {
        ArgumentNullException.ThrowIfNull(source);
        var predicate = BuildFilter(filter, source.Provider);
        try
        {
            return source.Where(predicate);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ModelQueryExecutionException("The model query could not be composed.",
                $"Expression: {predicate}; error: {exception.Message}");
        }
    }

    public IQueryable<TModel> ApplyFilter(IQueryable<TModel> source, Expression<Func<TModel, object>> selector,
        EFieldConditions condition, string value) => ApplyFilter(source, CreateCondition(GetField(selector), condition, value));

    public IEnumerable<TModel> ApplyFilter(IEnumerable<TModel> source, string filter) => ApplyFilter(source, ParseFilter(filter));

    public IEnumerable<TModel> ApplyFilter(IEnumerable<TModel> source, ParsedFilter<TModel> filter)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Where(CompileFilter(filter));
    }

    public IEnumerable<TModel> ApplyFilter(IEnumerable<TModel> source, Expression<Func<TModel, object>> selector,
        EFieldConditions condition, string value) => ApplyFilter(source, CreateCondition(GetField(selector), condition, value));

    public IQueryable<TModel> ApplySearch(IQueryable<TModel> source, string searchText, IReadOnlyList<string>? searchFields = null) =>
        ApplyFilter(source, CreateSearch(searchText, searchFields));

    public IEnumerable<TModel> ApplySearch(IEnumerable<TModel> source, string searchText, IReadOnlyList<string>? searchFields = null) =>
        ApplyFilter(source, CreateSearch(searchText, searchFields));

    public IQueryable SelectFields(IQueryable<TModel> source, FieldSelection selection)
    {
        ArgumentNullException.ThrowIfNull(source);
        var selector = GetSelectExpression(ResolveFields(selection));
        return source.Provider.CreateQuery(Expression.Call(typeof(Queryable), nameof(Queryable.Select),
            [typeof(TModel), selector.ReturnType], source.Expression, Expression.Quote(selector)));
    }

    public IEnumerable<dynamic> SelectFields(IEnumerable<TModel> source, FieldSelection selection)
    {
        ArgumentNullException.ThrowIfNull(source);
        var selector = GetSelectExpression(ResolveFields(selection));
        var projection = Expression.Lambda<Func<TModel, object>>(Expression.Convert(selector.Body, typeof(object)),
            selector.Parameters).Compile();
        return source.Select(projection);
    }

    private QueryField GetField(Expression<Func<TModel, object>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        Expression? expression = selector.Body;
        var path = new Stack<string>();
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } conversion)
            expression = conversion.Operand;
        while (expression is MemberExpression { Member: PropertyInfo property } member)
        {
            path.Push(property.Name);
            expression = member.Expression;
        }
        if (expression != selector.Parameters[0] || path.Count == 0)
            throw new ArgumentException("The selector must identify a model property path.", nameof(selector));
        return snapshot.GetFields().FirstOrDefault(field =>
            (field.NavigationProperties?.Select(segment => segment.PropertyName) ?? [])
            .Append(field.ReflectionName).SequenceEqual(path, StringComparer.Ordinal))
            ?? throw new ModelQueryNormalizationException("The selected property is not available for model queries.",
                $"Model: {typeof(TModel).FullName}; property path: {string.Join('.', path)}.");
    }

    private ParsedFilter<TModel> CreateCondition(QueryField field, EFieldConditions condition, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var conditionName = condition.GetEnumAlias();
        if (string.IsNullOrEmpty(conditionName))
            throw new ArgumentException("The field condition is not supported.", nameof(condition));
        var token = CreateToken(field, conditionName, value);
        return new ParsedFilter<TModel>(snapshot, $"{field.QueryNames[0]} {conditionName} \"{value}\"", token, [field]);
    }

    private ParsedFilter<TModel> CreateSearch(string searchText, IReadOnlyList<string>? searchFields)
    {
        ArgumentNullException.ThrowIfNull(searchText);
        if (searchFields?.Any(string.IsNullOrWhiteSpace) == true)
            throw new ModelQueryNormalizationException("Search field names must not be blank.");
        var fields = searchFields is { Count: > 0 }
            ? ResolveFields(FieldSelection.Include(searchFields.ToArray()))
            : snapshot.GetFields().Where(field => !field.SearchInfo.IsIgnored && !field.SearchInfo.IsNotSupported).ToArray();
        var unsupported = fields.Where(field => field.SearchInfo.IsNotSupported).ToArray();
        if (unsupported.Length > 0)
            throw new ModelQueryNormalizationException($"Search is not supported for fields: {string.Join(", ", unsupported.Select(field => field.ReflectionName))}.",
                $"Unsupported fields: {string.Join(", ", unsupported.Select(field => field.ReflectionName))}.");
        if (fields.Count == 0)
            throw new ModelQueryNormalizationException("No searchable fields are available.", "Search has no eligible fields.");

        FilterNode root = CreateToken(fields[0], "like", searchText);
        for (var index = 1; index < fields.Count; index++)
            root = new FilterBinaryNode(ExpressionType.OrElse, root, CreateToken(fields[index], "like", searchText));
        return new ParsedFilter<TModel>(snapshot, searchText, root, fields);
    }

    private Expression<Func<TModel, bool>> BuildFilter(ParsedFilter<TModel> filter, IQueryProvider? provider)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (!ReferenceEquals(filter.Snapshot, snapshot))
            throw new ModelQueryNormalizationException("The parsed filter belongs to another host. Parse it again in this host.");
        var predicate = new ModelQueryFilterExpressionBuilder(expressionOptions.Value, provider, likeTranslators)
            .Build<TModel>(filter.Root);
        if (applicationOptions.DebugMode)
        {
            logger.LogInformation("Model query filter: {filter}", filter.Expression);
            logger.LogInformation("Model query expression: {expression}", predicate.ToString());
        }
        return predicate;
    }

    private FilterConditionNode CreateToken(QueryField field, string condition, string value)
    {
        var token = new FieldToken(field.QueryNames[0], condition, value, 0, 0) { FieldInfo = field };
        if (!tokenizer.NormalizeCondition(token))
            throw new ModelQueryNormalizationException("The field condition is not supported.", $"Condition: {condition}.");
        tokenizer.NormalizeValue(token);
        return new FilterConditionNode(token);
    }

    private LambdaExpression GetSelectExpression(IReadOnlyList<QueryField> fields)
    {
        var duplicates = fields.GroupBy(field => field.ReflectionName, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => string.Join(", ", group.Select(GetFieldPath)))
            .ToArray();
        if (duplicates.Length > 0)
            throw new ModelQueryNormalizationException(
                $"Selected fields produce duplicate projection members: {string.Join("; ", duplicates)}.");
        var parameter = Expression.Parameter(typeof(TModel), "model");
        var members = fields.Select(field =>
        {
            if (field.NavigationProperties?.Any(segment => segment.IsCollection) == true)
                throw new ModelQueryNormalizationException("Collection navigation fields cannot be projected.",
                    $"Field: {field.ReflectionName}.");
            Expression member = parameter;
            foreach (var segment in field.NavigationProperties ?? [])
                member = Expression.Property(member, member.Type.GetProperty(segment.PropertyName)!);
            return (Name: field.ReflectionName, Value: Expression.Property(member, member.Type.GetProperty(field.ReflectionName)!));
        }).ToArray();
        var rowType = RuntimeProjectionTypeFactory.GetOrCreateType(members.Select(member =>
            new RuntimeProjectionProperty(member.Name, member.Value.Type)).ToArray());
        var init = Expression.MemberInit(Expression.New(rowType), members.Select(member =>
            Expression.Bind(rowType.GetProperty(member.Name)!, member.Value)));
        var selector = Expression.Lambda(init, parameter);
        if (applicationOptions.DebugMode)
            logger.LogInformation("Model query projection: {expression}", selector.ToString());
        return selector;
    }

    private static string GetFieldPath(QueryField field) =>
        string.Join('.', (field.NavigationProperties?.Select(segment => segment.PropertyName) ?? [])
            .Append(field.ReflectionName));

}
