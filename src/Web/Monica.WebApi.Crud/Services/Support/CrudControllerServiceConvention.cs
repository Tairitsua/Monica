using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.ApplicationModel.Abstractions;
using Monica.Tool.Extensions;
using Monica.WebApi.Annotations;
using Monica.WebApi.Crud.Abstractions;
using Monica.WebApi.Crud.Models;
using static Monica.WebApi.Crud.Services.Support.ConventionalRouteBuilder;
using MvcApplicationModel = Microsoft.AspNetCore.Mvc.ApplicationModels.ApplicationModel;

namespace Monica.WebApi.Crud.Services.Support;

/// <summary>
/// Convention applied only to auto-generated CRUD controllers.
/// </summary>
/// <param name="conventionalRouteBuilder">Builds conventional routes for generated controllers.</param>
/// <param name="httpMethodResolver">Resolves host-specific action-name and HTTP method conventions.</param>
/// <param name="logger">The logger instance.</param>
/// <param name="options">Auto CRUD controller configuration.</param>
/// <param name="applicationModel">Optional validated ownership used to expand the domain route token.</param>
public class CrudControllerServiceConvention(
    IConventionalRouteBuilder conventionalRouteBuilder,
    IConventionalHttpMethodResolver httpMethodResolver,
    ILogger<CrudControllerServiceConvention> logger,
    IOptions<CrudControllerOption> options,
    IApplicationModel? applicationModel = null)
    : IApplicationModelConvention
{

    public CrudControllerOption CrudControllerOption => options.Value;
    public ILogger<CrudControllerServiceConvention> Logger => logger;

    protected IConventionalRouteBuilder ConventionalRouteBuilder { get; } = conventionalRouteBuilder;

    public void Apply(MvcApplicationModel application)
    {
        ApplyForControllers(application);
    }
    protected virtual void ApplyForControllers(MvcApplicationModel application)
    {
        foreach (var controller in GetControllers(application))
        {
            var controllerType = controller.ControllerType.AsType();

            if (!controllerType.IsImplementInterface<ICrudApplicationService>())
            {
                continue;
            }

            var prefix = CrudControllerOption.ServiceNamePrefix;
            if (controller.ControllerName.StartsWith(prefix, StringComparison.Ordinal))
            {
                controller.ControllerName = controller.ControllerName[prefix.Length..];
            }

            ConfigureCrudController(controller);
        }
    }


    protected virtual IList<ControllerModel> GetControllers(MvcApplicationModel application)
    {
        return application.Controllers;
    }

    protected virtual void ConfigureCrudController(ControllerModel controller)
    {
        ConfigureApiExplorer(controller);
        ConfigureSelector(controller);
        ConfigureParameters(controller);
    }
    #region Controller API Visibility and Action Cleanup

    protected virtual void ConfigureApiExplorer(ControllerModel controller)
    {

        if (controller.ApiExplorer.IsVisible is not false)
        {
            RemoveDuplicateActions(controller.Actions);
        }

        foreach (var action in controller.Actions)
        {
            ConfigureApiExplorer(action);
        }
    }
    protected virtual void ConfigureApiExplorer(ActionModel action)
    {
        if (action.ApiExplorer.IsVisible != null)
        {
            return;
        }
    }


    private static void RemoveDuplicateActions(ICollection<ActionModel> actionModels)
    {
        var removeList = new List<ActionModel>();
        foreach (var grouping in actionModels.GroupBy(p => p.ActionName).Where(p => p.Count() > 1))
        {

            removeList.AddRange(grouping.OrderByDescending(p =>
                ((OverrideServiceAttribute?) p.Attributes.FirstOrDefault(a =>
                    a.GetType() == typeof(OverrideServiceAttribute)))?.Order ?? int.MinValue).Skip(1));
        }

        foreach (var actionModel in removeList)
        {
            actionModels.Remove(actionModel);
        }
    }

    #endregion

    #region Controller Parameter Adjustments
    protected virtual void ConfigureParameters(ControllerModel controller)
    {
        /* Default binding system of Asp.Net Core for a parameter
         * 1. Form values
         * 2. Route values.
         * 3. Query string.
         */

        foreach (var action in controller.Actions)
        {
            foreach (var prm in action.Parameters)
            {
                if (prm.ParameterType == typeof(CancellationToken))
                {
                    prm.BindingInfo ??= new BindingInfo();
                    prm.BindingInfo.BindingSource = BindingSource.Special;
                    continue;
                }

                if (prm.BindingInfo != null)
                {
                    continue;
                }
                if (!IsScalarParameter(prm.ParameterInfo.ParameterType))
                {
                    if (CanUseFormBodyBinding(action, prm))
                    {
                        prm.BindingInfo = BindingInfo.GetBindingInfo([new FromBodyAttribute()]);
                    }
                }
            }
        }
    }

    protected virtual bool CanUseFormBodyBinding(ActionModel action, ParameterModel parameter)
    {
        //We want to use "id" as path parameter, not body!
        if (parameter.ParameterName == "id")
        {
            return false;
        }

        foreach (var selector in action.Selectors)
        {
            foreach (var actionConstraint in selector.ActionConstraints)
            {
                var httpMethodActionConstraint = actionConstraint as HttpMethodActionConstraint;
                if (httpMethodActionConstraint == null)
                {
                    continue;
                }

                if (httpMethodActionConstraint.HttpMethods.All(hm => hm is "GET" or "DELETE" or "TRACE" or "HEAD"))
                {
                    return false;
                }
            }
        }

        return true;
    }


    #endregion


    #region Controller and Action Selector Configuration

    protected virtual void ConfigureSelector(ControllerModel controller)
    {
        RemoveEmptySelectors(controller.Selectors);


        // Check whether the controller defines a RouteAttribute; if it does, use it instead of the global root path.
        var controllerRouteAttribute = controller.Attributes.OfType<RouteAttribute>().FirstOrDefault();
        // When a controller already has [Route], generate a relative path.

        // Configure the route prefix for the endpoint.
        var rootPath = controllerRouteAttribute == null ? options.Value.RoutePath : "";
        if (rootPath.Contains("{domain}", StringComparison.Ordinal))
        {
            var assembly = controller.ControllerType.Assembly;
            var domain = applicationModel?.FindRole(assembly)?.DomainId
                ?? applicationModel?.Domains.Values.SingleOrDefault(candidate => candidate.AssemblyName == assembly.GetName().Name)?.Id;
            if (domain is null)
                throw new InvalidOperationException($"CRUD route '{{domain}}' requires a declared application domain or role for controller '{controller.ControllerType.FullName}'.");
            rootPath = rootPath.Replace("{domain}", domain, StringComparison.Ordinal);
        }

        foreach (var action in controller.Actions)
        {
            ConfigureSelector(rootPath, controller.ControllerName, action);
        }
    }

    protected virtual void ConfigureSelector(string rootPath, string controllerName, ActionModel action)
    {
        RemoveEmptySelectors(action.Selectors);

        if (!action.Selectors.Any())
        {
            AddMoServiceSelector(rootPath, controllerName, action);
        }
        else
        {
            NormalizeSelectorRoutes(rootPath, controllerName, action);
        }
    }

    protected virtual void AddMoServiceSelector(string rootPath, string controllerName, ActionModel action)
    {
        var httpMethod = SelectHttpMethod(action);

        var abpServiceSelectorModel = new SelectorModel
        {
            AttributeRouteModel = CreateMoServiceAttributeRouteModel(rootPath, controllerName, action, httpMethod),
            ActionConstraints = { new HttpMethodActionConstraint([httpMethod]) }
        };

        action.Selectors.Add(abpServiceSelectorModel);
    }

    protected virtual void NormalizeSelectorRoutes(string rootPath, string controllerName, ActionModel action)
    {
        foreach (var selector in action.Selectors)
        {
            var httpMethod = selector.ActionConstraints
                .OfType<HttpMethodActionConstraint>()
                .FirstOrDefault()?
                .HttpMethods?
                .FirstOrDefault() ?? SelectHttpMethod(action);

            selector.AttributeRouteModel ??= CreateMoServiceAttributeRouteModel(rootPath, controllerName, action, httpMethod);

            if (!selector.ActionConstraints.OfType<HttpMethodActionConstraint>().Any())
            {
                selector.ActionConstraints.Add(new HttpMethodActionConstraint([httpMethod]));
            }
        }
    }

    /// <summary>
    /// Infers the HTTP method from the action name.
    /// </summary>
    /// <param name="action">The action model to inspect.</param>
    /// <returns>The inferred HTTP method.</returns>
    protected virtual string SelectHttpMethod(ActionModel action)
    {
        return httpMethodResolver.Resolve(action.ActionName);
    }

    /// <summary>
    /// Creates the route metadata used for the generated endpoint.
    /// </summary>
    /// <param name="rootPath">The root path prefix.</param>
    /// <param name="controllerName">The controller name.</param>
    /// <param name="action">The action model.</param>
    /// <param name="httpMethod">The resolved HTTP method.</param>
    /// <returns>The generated route model.</returns>
    protected virtual AttributeRouteModel CreateMoServiceAttributeRouteModel(string rootPath, string controllerName, ActionModel action, string httpMethod)
    {
        return new AttributeRouteModel(
            new RouteAttribute(
                ConventionalRouteBuilder.Build(rootPath, controllerName, action, httpMethod)
            )
        );
    }

    protected virtual void RemoveEmptySelectors(IList<SelectorModel> selectors)
    {
        selectors
            .Where(IsEmptySelector)
            .ToList()
            .ForEach(s => selectors.Remove(s));
    }

    protected virtual bool IsEmptySelector(SelectorModel selector)
    {
        return selector.AttributeRouteModel == null
               && selector.ActionConstraints.IsNullOrEmptySet()
               && selector.EndpointMetadata.IsNullOrEmptySet();
    }
    #endregion
}
