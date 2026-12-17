using Monica.Core.JsonSerialization.Services.Support;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Monica.WebApi.Crud.Abstractions;

namespace Monica.WebApi.Crud.Services.Support;

/// <summary>
/// Builds conventional routes for generated AutoController actions.
/// </summary>
/// <param name="httpMethodResolver">The current host's HTTP method convention resolver.</param>
public class ConventionalRouteBuilder(IConventionalHttpMethodResolver httpMethodResolver)
    : IConventionalRouteBuilder
{
    /// <inheritdoc />
    public virtual string Build(
        string rootPath,
        string controllerName,
        ActionModel action,
        string httpMethod)
    {

        // If rootPath is empty, a custom Route attribute already exists, so a relative path must be used for route composition.
        var url = string.IsNullOrEmpty(rootPath) ? $"{NormalizeControllerNameCase(controllerName)}" : $"{rootPath}/{NormalizeControllerNameCase(controllerName)}";

        //Add {id} path if needed
        var idParameterModel = action.Parameters.FirstOrDefault(p => p.ParameterName == "id");
        if (idParameterModel != null)
        {
            if (IsScalarParameter(idParameterModel.ParameterType))
            {
                url += "/{id}";
            }
            else
            {
                var properties = idParameterModel
                    .ParameterType
                    .GetProperties(BindingFlags.Instance | BindingFlags.Public);

                foreach (var property in properties)
                {
                    url += "/{" + NormalizeIdPropertyNameCase(property) + "}";
                }
            }
        }

        //Add action name if needed
        var actionNameInUrl = NormalizeUrlActionName(rootPath, controllerName, action, httpMethod);
        if (!string.IsNullOrEmpty(actionNameInUrl))
        {
            url += $"/{NormalizeActionNameCase(actionNameInUrl)}";

            //Add secondary Id
            var secondaryIds = action.Parameters
                .Where(p => p.ParameterName.EndsWith("Id", StringComparison.Ordinal)).ToList();
            if (secondaryIds.Count == 1)
            {
                url += $"/{{{NormalizeSecondaryIdNameCase(secondaryIds[0])}}}";
            }
        }

        return url;
    }

    protected virtual string NormalizeUrlActionName(string rootPath, string controllerName, ActionModel action,
        string httpMethod)
    {
        var name = httpMethodResolver.RemovePrefix(action.ActionName, httpMethod);
        return name.EndsWith("Async", StringComparison.Ordinal) ? name[..^5] : name;
    }

    internal static bool IsScalarParameter(Type parameterType)
    {
        var type = Nullable.GetUnderlyingType(parameterType) ?? parameterType;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)
               || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)
               || type == typeof(Guid);
    }

    // Existing routes split only ASCII lowercase-to-uppercase transitions, including after an initial acronym.
    private static string RouteSegment(string name) =>
        Regex.Replace(JsonCamelCaseNamingPolicy.Instance.ConvertName(name), "(?<=[a-z])[A-Z]", static match => "-" + char.ToLowerInvariant(match.Value[0]));

    protected virtual string NormalizeControllerNameCase(string controllerName)
    {
        return RouteSegment(controllerName);
    }

    protected virtual string NormalizeActionNameCase(string actionName)
    {
        return RouteSegment(actionName);
    }

    protected virtual string NormalizeIdPropertyNameCase(PropertyInfo property)
    {
        return property.Name;
    }

    protected virtual string NormalizeSecondaryIdNameCase(ParameterModel secondaryId)
    {
        return secondaryId.ParameterName;
    }
}
