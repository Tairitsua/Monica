using System.Collections;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
    IOptions<ModelQueryExpressionOptions> options,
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
            catch (ModelQueryValueConversionException error)
            {
                if (token.ValueStr.Length == 0 && token.Conditions is EFieldConditions.Equal or EFieldConditions.Unequal)
                {
                    var test = token.Conditions == EFieldConditions.Equal ? "empty" : "not empty";
                    valueError.AppendLine($"Field '{token.FieldStr}' ({token.FieldInfo!.TypeInfo.TypeName}) cannot be compared to empty text. " +
                        $"Use '{token.FieldStr} is \"{test}\"' to test for emptiness.");
                }
                else
                {
                    valueError.AppendLine($"Field '{token.FieldStr}': {error.Message}");
                }
                continue;
            }

            context.Tokens.Add(token);
        }

        var finalError = new StringBuilder();
        if (fieldError.Length > 0)
        {
            finalError.AppendLine(
                $"Unknown fields: {fieldError.ToString().TrimEnd(',')}. Supported query names: {string.Join(',', snapshot.GetAllQueryNames())}.");
        }

        if (conditionError.Length > 0)
        {
            finalError.AppendLine($"Unknown conditions: {conditionError.ToString().TrimEnd(',')}. Supported conditions: {GetEnumRange(typeof(EFieldConditions))}.");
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
                displayMessage: "The model query filter could not be normalized.",
                technicalDetail: finalError.ToString().TrimEnd());
        }
    }

    public bool NormalizeField(FieldToken token)
    {
        token.FieldInfo = snapshot.GetField(token.FieldStr);
        // Symbolic operators can touch a field name. Prefer an explicitly declared name before
        // separating an operator prefix from the token for the boolean parser.
        while (token.FieldInfo is null && token.FieldStr.Length > 1 && token.FieldStr[0] is '!' or '&' or '|')
        {
            token.FieldStr = token.FieldStr[1..];
            token.Start++;
            token.FieldInfo = snapshot.GetField(token.FieldStr);
        }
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
        if (token.Conditions == EFieldConditions.In && token.ValueStr.Contains(options.Value.FilterMultiSeparator))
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
                    (?<Field>[^()\s]+)\s+(?<Condition>\S+)\s+"(?<Value>.*?)"
                    """, RegexOptions.Compiled)]
    private static partial Regex ExpressionRegex();
}
