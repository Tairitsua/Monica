using System.Collections;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Monica.Core;
using Monica.WebApi.ModelQuery.Abstractions;
using Monica.WebApi.ModelQuery.Exceptions;
using Monica.WebApi.ModelQuery.Models;
using Monica.Tool.Extensions;
using Monica.Tool.Text;

namespace Monica.WebApi.ModelQuery.Services;

internal partial class ExpressionTokenizer<TModel>(
    IModelQuerySnapshot<TModel> snapshot,
    IModelQueryValueConverter converter,
    IModelQueryExpressionGenerator gen,
    IMonicaApplicationOptions applicationOptions,
    ILogger<ExpressionTokenizer<TModel>> logger) : IModelQueryExpressionTokenizer<TModel>
{
    public void ExtractComponent(TokenizerContext context)
    {
        var fieldError = new StringBuilder();
        var conditionError = new StringBuilder();
        var valueError = new StringBuilder();
        var regex = ExpressionRegex();
        foreach (var match in regex.Matches(context.OriginExpression).Cast<Match>())
        {
            var fieldGroup = match.Groups["Field"];
            var conditionGroup = match.Groups["Condition"];
            var valueGroup = match.Groups["Value"];
            var token = new FieldToken(fieldGroup.Value, conditionGroup.Value, valueGroup.Value,
                fieldGroup.Index, valueGroup.Index + valueGroup.Length);

            if (!NormalizeField(token))
            {
                fieldError.Append($"{token.FieldStr},");
                continue;
            }

            if (!NormalizeCondition(token))
            {
                conditionError.Append($"{token.ConditionStr},");
                continue;
            }

            try
            {
                NormalizeValue(token);
            }
            catch (ModelQueryValueConversionException e)
            {
                valueError.AppendLine(e.Message);
                continue;
            }

            context.Tokens.Add(token);
        }

        var finalError = new StringBuilder();
        if (fieldError.Length > 0)
        {
            finalError.AppendLine(
                $"字段{fieldError.ToString().TrimEnd(',')}无法识别。支持的查询名称有：{string.Join(',', snapshot.GetAllQueryNames())}");
        }

        if (conditionError.Length > 0)
        {
            finalError.AppendLine($"条件{conditionError.ToString().TrimEnd(',')}无法识别。支持的条件有：{GetEnumRange(typeof(EFieldConditions))}");
        }

        if (valueError.Length > 0)
        {
            finalError.AppendLine(valueError.ToString());
        }


        if (finalError.Length > 0)
        {

            if (applicationOptions.DebugMode)
            {
                logger.LogError("Expression tokenize encountered error: {exp}\n Errors:\n{errors}",
                    context.OriginExpression, finalError.ToString().TrimEnd());
            }
            throw new ModelQueryNormalizationException(
                displayMessage: "查询表达式解析失败",
                technicalDetail: finalError.ToString().TrimEnd());
        }
    }

    public bool NormalizeField(FieldToken token)
    {
        token.FieldInfo = snapshot.GetField(token.FieldStr);
        return token.FieldInfo != null;
    }

    public bool NormalizeCondition(FieldToken token)
    {
        if (!token.ConditionStr.TryParseAlias(out EFieldConditions conditions)) return false;
        token.Conditions = conditions;
        return true;
    }


    public void NormalizeValue(FieldToken token)
    {
        if (token.Conditions == EFieldConditions.Is)
        {
            token.ConvertedValue = token.ValueStr;
            return;
        }

        if (token.Conditions == EFieldConditions.ExpLike)
        {
            token.ConvertedValue = token.ValueStr.ToEnPunctuation();
            return;
        }
        if (token.Conditions == EFieldConditions.NotLike)
        {
            token.Features |= EFieldConditionFeatures.Not;
            token.Conditions = EFieldConditions.Like;
        }
        if (token.Conditions == EFieldConditions.In && token.ValueStr.Contains(','))
        {
            token.Features |= EFieldConditionFeatures.Multi;
        }

        if (token.Conditions == EFieldConditions.Like && !token.FieldInfo!.SearchInfo.IsNotSupported)
        {
            token.Features |= EFieldConditionFeatures.Fuzzy;
        }
        token.ConvertedValue = converter.ConvertEntrance(token.ValueStr, token.FieldInfo!.TypeInfo, token.Features);
        if (token.ConvertedValue is IList)
        {
            token.Features |= EFieldConditionFeatures.Multi;
        }
    }

    public NormalizedFilter GenFinalExpression(TokenizerContext context)
    {
        // Additional parameter values injected into generated Dynamic LINQ expressions. The generator appends to
        // this list for every token, so the parameter indexes it emits match the final parameter order.
        var supplementObjects = new List<object>();
        foreach (var (index, token) in context.Tokens.WithIndex())
        {
            var fieldInfo = token.FieldInfo!;
            token.TokenExpression = fieldInfo.BlendNavigationParam(gen.GenerateTokenExpression(token, index, context.Tokens.Count, supplementObjects));
            if (token.Features.HasTheFlag(EFieldConditionFeatures.Not))
            {
                token.TokenExpression = $"!({token.TokenExpression})";
            }

            if (token.Conditions.HasTheFlag(EFieldConditions.ExpLike))
            {
                token.TokenExpression = $"({token.TokenExpression})";
            }
        }

        var parameters = context.Tokens.Select(p => p.ConvertedValue).ToList();
        parameters.AddRange(supplementObjects);
        return new NormalizedFilter(context.GetFinalExpression(), parameters, context);
    }


    /// <summary>
    /// Returns the supported literal values for the specified enum type.
    /// </summary>
    /// <param name="type">The enum type to inspect.</param>
    /// <returns>A comma-separated list of supported values.</returns>
    private static string GetEnumRange(Type type)
    {
        return Enum.GetValues(type).Cast<Enum>()
            .Select(p => p.GetEnumAlias()).Where(p => p.IsNotNullOrEmpty())
            .StringJoin(',');
    }

    /// <summary>
    /// Regular expression used to tokenize filter expressions.
    /// </summary>
    /// <returns>The compiled tokenizer regex.</returns>
    [GeneratedRegex("""
                    (?<Field>[^(\s]+) (?<Condition>[\S]+) "(?<Value>.*?)"
                    """, RegexOptions.Compiled)]
    private static partial Regex ExpressionRegex();
}
