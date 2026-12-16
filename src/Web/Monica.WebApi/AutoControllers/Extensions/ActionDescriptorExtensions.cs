using System.Collections.Immutable;
using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Monica.Tool.Extensions;

namespace Monica.WebApi.AutoControllers.Extensions;

public static class ActionDescriptorExtensions
{
    public static ControllerActionDescriptor AsControllerActionDescriptor(this ActionDescriptor actionDescriptor)
    {
        if (!actionDescriptor.IsControllerAction())
        {
            throw new Exception($"{nameof(actionDescriptor)} should be type of {typeof(ControllerActionDescriptor).AssemblyQualifiedName}");
        }

        return (actionDescriptor as ControllerActionDescriptor)!;
    }

    public static MethodInfo GetMethodInfo(this ActionDescriptor actionDescriptor)
    {
        return actionDescriptor.AsControllerActionDescriptor().MethodInfo;
    }

    public static Type GetReturnType(this ActionDescriptor actionDescriptor)
    {
        return actionDescriptor.GetMethodInfo().ReturnType;
    }

    public static bool HasObjectResult(this ActionDescriptor actionDescriptor)
    {
        return ActionResultHelper.IsObjectResult(actionDescriptor.GetReturnType());
    }

    public static bool IsControllerAction(this ActionDescriptor actionDescriptor)
    {
        return actionDescriptor is ControllerActionDescriptor;
    }

    public static bool IsPageAction(this ActionDescriptor actionDescriptor)
    {
        return actionDescriptor is PageActionDescriptor;
    }
    
    public static PageActionDescriptor AsPageAction(this ActionDescriptor actionDescriptor)
    {
        if (!actionDescriptor.IsPageAction())
        {
            throw new Exception($"{nameof(actionDescriptor)} should be type of {typeof(PageActionDescriptor).AssemblyQualifiedName}");
        }

        return (actionDescriptor as PageActionDescriptor)!;
    }
}

/// <summary>
/// Classifies MVC return types for AutoController response metadata.
/// </summary>
public static class ActionResultHelper
{
    /// <summary>
    /// Gets the immutable MVC result types that carry an object-shaped response.
    /// </summary>
    public static ImmutableArray<Type> ObjectResultTypes { get; } =
        [typeof(JsonResult), typeof(ObjectResult), typeof(NoContentResult)];

    /// <summary>
    /// Determines whether a return type represents an object-shaped response.
    /// </summary>
    /// <param name="returnType">The return type to classify.</param>
    /// <param name="excludeTypes">Result types that should be treated as non-object results.</param>
    /// <returns><see langword="true" /> when the type carries an object response; otherwise, <see langword="false" />.</returns>
    public static bool IsObjectResult(Type returnType, params Type[] excludeTypes)
    {
        if (returnType == typeof(Task))
        {
            returnType = typeof(void);
        }
        else if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            returnType = returnType.GenericTypeArguments[0];
        }

        if (!excludeTypes.IsNullOrEmptySet() && excludeTypes.Any(t => t.IsAssignableFrom(returnType)))
        {
            return false;
        }

        if (!typeof(IActionResult).IsAssignableFrom(returnType))
        {
            return true;
        }

        return ObjectResultTypes.Any(t => t.IsAssignableFrom(returnType));
    }
}
