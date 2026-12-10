using System.Collections;
using Microsoft.Extensions.Options;
using Monica.WebApi.ModelQuery.Abstractions;
using Monica.WebApi.ModelQuery.Exceptions;
using Monica.WebApi.ModelQuery.Models;
using Monica.WebApi.ModelQuery.Utils;
using Monica.Tool.Extensions;
using Monica.Tool.Text;

namespace Monica.WebApi.ModelQuery.Services;

internal class TypeConverter(IOptions<ModelQueryExpressionOptions> options) : IModelQueryValueConverter
{
    protected ModelQueryExpressionOptions Options = options.Value;

    private static IList ToStrongTypeList(IEnumerable<object> values, Type elementType)
    {
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;
        foreach (var item in values) list.Add(item);
        return list;
    }

    public object ConvertEntrance(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if (features.HasTheFlag(EFieldConditionFeatures.Multi) && value.Contains(Options.FilterMultiSeparator))
        {
            return ToStrongTypeList(value.Split(Options.FilterMultiSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(singleValue => ConvertEntrance(singleValue, typeSetting, features)), typeSetting.OriginUnderlyingType);
        }

        switch (typeSetting.BasicType)
        {
            case EBasicType.IsDouble:
                return ConvertDouble(value, typeSetting, features);
            case EBasicType.IsInt:
                return ConvertInt(value, typeSetting, features);
            case EBasicType.IsLong:
                return ConvertLong(value, typeSetting, features);
            case EBasicType.IsDecimal:
                return ConvertDecimal(value, typeSetting, features);
            case EBasicType.IsEnum:
                return ConvertEnum(value, typeSetting, features);
            case EBasicType.IsString:
                return ConvertString(value, typeSetting, features);
            case EBasicType.IsBoolean:
                return ConvertBoolean(value, typeSetting, features);
            case EBasicType.IsDateTime:
                return ConvertDateTime(value, typeSetting, features);
            case EBasicType.IsDateOnly:
                return ConvertDateOnly(value, typeSetting, features);
            case EBasicType.IsTimeOnly:
                return ConvertTimeOnly(value, typeSetting, features);
            case EBasicType.IsGuid:
                return ConvertGuid(value, typeSetting, features);
            case EBasicType.IsTimeSpan:
                return ConvertTimeSpan(value, typeSetting, features);
            case EBasicType.IsChar:
            case EBasicType.IsClass:
            case EBasicType.IsFloat:
            default: throw new ModelQueryValueConversionException(
                displayMessage: "The field value could not be converted.",
                technicalDetail: $"Unsupported type: {typeSetting.OriginType.GetCleanFullName()}.");
        }
    }


    public object ConvertBoolean(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if (TextValueParser.TryToBool(value.ToLower(), out var boolResult))
        {
            return boolResult;
        }

        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return value;
        }

        throw new ModelQueryValueConversionException(
            displayMessage: "Invalid boolean value.",
            technicalDetail: $"Cannot convert '{value}' to Boolean.");
    }

    #region DateTime-related
    public object ConvertTimeSpan(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return value;
        }
        if (TimeSpan.TryParse(value, out var timeSpanResult))
        {
            return timeSpanResult;
        }

        throw new ModelQueryValueConversionException(
            displayMessage: "Invalid time span.",
            technicalDetail: $"Cannot convert '{value}' to TimeSpan.");
    }


    public object ConvertDateTime(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return value;
        }

        if (TemporalValueParser.TryToDateTime(value, out var dateTime))
        {
            return dateTime;
        }

        throw new ModelQueryValueConversionException(
            displayMessage: "Invalid date and time.",
            technicalDetail: $"Cannot convert '{value}' to DateTime.");
    }

    public object ConvertTimeOnly(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return value;
            // As of 2024-04-29, the PgSQL provider still does not support TimeOnly.ToString().
        }
        if (TemporalValueParser.TryToTimeOnly(value, out var time))
        {
            return time;
        }

        throw new ModelQueryValueConversionException(
            displayMessage: "Invalid time.",
            technicalDetail: $"Cannot convert '{value}' to TimeOnly.");
    }
    public object ConvertDateOnly(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {

        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return value;
            // As of 2024-04-29, the PgSQL provider still does not support DateOnly.ToString().
        }

        if (TemporalValueParser.TryToDateOnly(value, out var time))
        {
            return time;
        }

        throw new ModelQueryValueConversionException(
            displayMessage: "Invalid date.",
            technicalDetail: $"Cannot convert '{value}' to DateOnly.");
    }
    #endregion



    #region Numeric-related

    public object ConvertDouble(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return value;
        }

        if (double.TryParse(value, out var doubleResult))
        {
            return doubleResult;
        }

        throw new ModelQueryValueConversionException(
            displayMessage: "Invalid numeric value.",
            technicalDetail: $"Cannot convert '{value}' to Double.");
    }

    public object ConvertLong(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return value;
        }
        if (long.TryParse(value, out var result))
        {
            return result;
        }
        throw new ModelQueryValueConversionException(
            displayMessage: "Invalid numeric value.",
            technicalDetail: $"Cannot convert '{value}' to Int64.");
    }

    public object ConvertInt(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return value;
        }
        if (int.TryParse(value, out var result))
        {
            return result;
        }
        throw new ModelQueryValueConversionException(
            displayMessage: "Invalid numeric value.",
            technicalDetail: $"Cannot convert '{value}' to Int32.");
    }

    public object ConvertDecimal(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return value;
        }
        if (decimal.TryParse(value, out var result))
        {
            return result;
        }
        throw new ModelQueryValueConversionException(
            displayMessage: "Invalid numeric value.",
            technicalDetail: $"Cannot convert '{value}' to Decimal.");
    }
    #endregion


    public object ConvertEnum(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return EnumAliasParser.TryParseAlias(typeSetting.OriginUnderlyingType, value, out var matches, true)
                ? ToStrongTypeList((List<Enum>)matches, typeSetting.OriginUnderlyingType)
                : FieldResult.JumpThisField();
        }
        try
        {
            return Enum.Parse(typeSetting.OriginUnderlyingType, value, true);
        }
        catch (Exception e)
        {
            throw new ModelQueryValueConversionException(
                displayMessage: "Invalid enum value.",
                technicalDetail: e.Message);
        }
    }
    public object ConvertString(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return value.Contains('%') ? value : $"%{value}%";
        }
        return value;
    }
    public object ConvertGuid(string value, QueryFieldTypeInfo typeSetting, EFieldConditionFeatures features)
    {
        if ((features & EFieldConditionFeatures.Fuzzy) != 0)
        {
            return value;
        }
        if (Guid.TryParse(value, out var guid))
        {
            return guid;
        }

        throw new ModelQueryValueConversionException(
            displayMessage: "Invalid unique identifier.",
            technicalDetail: $"Cannot convert '{value}' to Guid.");
    }


}
