using System.Reflection;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Monica.Tool.Extensions;
using Monica.Tool.Helpers;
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
        var url = rootPath.IsNullOrEmpty() ? $"{NormalizeControllerNameCase(controllerName)}" : $"{rootPath}/{NormalizeControllerNameCase(controllerName)}";

        //Add {id} path if needed
        var idParameterModel = action.Parameters.FirstOrDefault(p => p.ParameterName == "id");
        if (idParameterModel != null)
        {
            if (TypeHelper.IsPrimitiveExtended(idParameterModel.ParameterType, includeEnums: true))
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
        if (!actionNameInUrl.IsNullOrEmpty())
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
        var actionNameInUrl = httpMethodResolver
            .RemovePrefix(action.ActionName, httpMethod)
            .RemovePostFix("Async");

        return actionNameInUrl;
    }


    protected virtual string NormalizeControllerNameCase(string controllerName)
    {
        return controllerName.ToKebabCase();
    }

    protected virtual string NormalizeActionNameCase(string actionName)
    {
        return actionName.ToKebabCase();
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
