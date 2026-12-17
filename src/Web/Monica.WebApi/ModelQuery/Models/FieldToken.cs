using Monica.ApplicationModel.ModelQuery.Annotations;
namespace Monica.WebApi.ModelQuery.Models;

internal class FieldToken(string fieldStr, string conditionStr, string valueStr, int start, int end)
{
    /// <summary>
    /// Field query name in the original expression.
    /// </summary>
    public string FieldStr { get; set; } = fieldStr;

    /// <summary>
    /// Condition token in the original expression.
    /// </summary>
    public string ConditionStr { get; set; } = conditionStr;

    /// <summary>
    /// Value token in the original expression.
    /// </summary>
    public string ValueStr { get; set; } = valueStr;

    /// <summary>
    /// Resolved field metadata.
    /// </summary>
    public QueryField? FieldInfo { get; set; }

    /// <summary>
    /// Resolved field condition.
    /// </summary>
    public EFieldConditions Conditions { get; set; }

    /// <summary>
    /// Resolved field-condition features.
    /// </summary>
    public EFieldConditionFeatures Features { get; set; }

    /// <summary>
    /// Converted value.
    /// </summary>
    public object? ConvertedValue { get; set; }

    /// <summary>
    /// Start index in the original expression.
    /// </summary>
    public int Start { get; set; } = start;

    /// <summary>
    /// End index in the original expression.
    /// </summary>
    public int End { get; set; } = end;

    public override string ToString()
    {
        var flags = string.Join(',', Enum.GetValues<EFieldConditionFeatures>().Where(flag => flag != EFieldConditionFeatures.None && Features.HasFlag(flag)));
        var suffix = string.IsNullOrEmpty(flags) ? string.Empty : $" with {flags}";
        return $"{FieldStr} {ConditionStr} \"{ValueStr}\" -> {FieldInfo} {Conditions} \"{ConvertedValue}\" {suffix}";
    }
}

internal class TokenizerContext(string originExpression)
{
    public string OriginExpression { get; } = originExpression;

    public List<FieldToken> Tokens { get; } = [];
}

/// <summary>
/// Field condition features.
/// </summary>
[Flags]
internal enum EFieldConditionFeatures
{
    None,
    /// <summary>
    /// Multi-value mode. Enabled for <c>in</c> values containing the configured separator.
    /// </summary>
    Multi = 1 << 0,
    /// <summary>
    /// Fuzzy-match mode. Enabled by default when <c>like</c> is used and the field type supports it.
    /// </summary>
    Fuzzy = 1 << 1,

    /// <summary>
    /// Negates the condition result.
    /// </summary>
    Not = 1 << 2,
}

/// <summary>
/// Supported ModelQuery field conditions.
/// </summary>
public enum EFieldConditions
{
    /// <summary>
    /// No condition.
    /// </summary>
    None,
    /// <summary>
    /// Equal to.
    /// </summary>
    [EnumAlias("=")]
    Equal,
    /// <summary>
    /// String pattern match, such as <c>xx%</c>.
    /// </summary>
    [EnumAlias("like")]
    Like,
    /// <summary>
    /// Included in a value list.
    /// </summary>
    [EnumAlias("in")]
    In,
    /// <summary>
    /// Greater than.
    /// </summary>
    [EnumAlias(">")]
    GreaterThan,
    /// <summary>
    /// Less than.
    /// </summary>
    [EnumAlias("<")]
    LessThan,
    /// <summary>
    /// Greater than or equal to.
    /// </summary>
    [EnumAlias(">=")]
    GreaterThanOrEqual,
    /// <summary>
    /// Less than or equal to.
    /// </summary>
    [EnumAlias("<=")]
    LessThanOrEqual,
    /// <summary>
    /// Not equal to.
    /// </summary>
    [EnumAlias("!=")]
    Unequal,
    /// <summary>
    /// Expression-based pattern match.
    /// </summary>
    [EnumAlias("explike")]
    ExpLike,
    /// <summary>
    /// Negated pattern match.
    /// </summary>
    [EnumAlias("notlike")]
    NotLike,
    /// <summary>
    /// Identity check, primarily used for null and non-null checks.
    /// </summary>
    [EnumAlias("is")]
    Is,
}
