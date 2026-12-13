using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Monica.WebApi.Crud.Abstractions;

/// <summary>Builds routes for convention-based CRUD actions.</summary>
public interface IConventionalRouteBuilder
{
    /// <summary>Combines the host route prefix, logical resource name and action using the resolved HTTP method.</summary>
    string Build(
        string rootPath,
        string controllerName,
        ActionModel action,
        string httpMethod);
}
