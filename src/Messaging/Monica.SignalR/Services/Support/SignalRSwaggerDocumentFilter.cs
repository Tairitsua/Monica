using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi;
using Monica.ApplicationModel.Abstractions;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.SignalR.Annotations;
using Monica.SignalR.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Monica.SignalR.Services.Support;

/// <summary>Generates documentation-only operations after applying document and concrete hub admission rules.</summary>
internal sealed class SignalRSwaggerDocumentFilter(
    SignalRSwaggerOptions options,
    Func<string, ApiDescription, bool> shouldInclude,
    ITypeActivationPolicy activation,
    ILogger<SignalRSwaggerDocumentFilter> logger) : IDocumentFilter
{
    private const string JSON_MEDIA_TYPE = "application/json";

    public void Apply(OpenApiDocument document, DocumentFilterContext context)
    {
        var nullability = new NullabilityInfoContext();
        foreach (var type in options.Assemblies.SelectMany(ReadTypes).OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            if (!type.IsVisible || type.ContainsGenericParameters || !(type.IsClass || type.IsInterface)
                || type.GetCustomAttribute<SignalRHubAttribute>(inherit: false) is not { } hub) continue;

            var candidateDocuments = hub.DocumentNames ?? options.DocumentNames;
            if (candidateDocuments is { Length: > 0 }
                && !candidateDocuments.Contains(context.DocumentName, StringComparer.OrdinalIgnoreCase)) continue;

            var routeConcreteHub = activation is IApplicationModel && !type.IsAbstract && typeof(Hub).IsAssignableFrom(type);
            if (routeConcreteHub && activation.GetActivation(type, TypeActivationKind.Endpoint) == ActivationMode.Disabled)
                continue;

            var hubPath = string.IsNullOrWhiteSpace(hub.Path) ? $"/{type.Name}" : "/" + hub.Path.Trim('/');
            var tag = string.IsNullOrWhiteSpace(hub.Tag) ? type.Name : hub.Tag.Trim();
            foreach (var method in DiscoverMethods(type, hub.HubMethodsScan))
            {
                if (method.IsSpecialName || IsFrameworkMethod(method) || method.IsDefined(typeof(SignalRHiddenAttribute), inherit: true))
                    continue;

                var attribute = method.GetCustomAttribute<SignalRMethodAttribute>();
                if (attribute is null && !hub.AutoDiscoverMethods) continue;

                var methodName = string.IsNullOrWhiteSpace(attribute?.Name) ? method.Name : attribute.Name;
                var path = $"{hubPath}/{methodName.TrimStart('/')}";
                if (routeConcreteHub && !shouldInclude(context.DocumentName, new ApiDescription
                    {
                        RelativePath = path,
                        HttpMethod = HttpMethods.Post,
                        GroupName = hub.DocumentNames is not null ? context.DocumentName : tag,
                        ActionDescriptor = new ActionDescriptor { EndpointMetadata = [new HubMetadata(type), method] }
                    })) continue;

                // Filter before generating schemas, tags or paths so excluded roles and methods leave no evidence.
                AddOperation(document, context, type, hub, method, attribute, methodName, path, tag, nullability);
            }
        }
    }

    private IEnumerable<Type> ReadTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            logger.LogWarning(exception, "Some types from assembly {AssemblyName} could not be scanned for SignalR documentation.", assembly.FullName);
            return exception.Types.OfType<Type>();
        }
    }

    private static IEnumerable<MethodInfo> DiscoverMethods(Type type, SignalRHubMethodsScan scan)
    {
        if (!type.IsInterface)
        {
            var flags = BindingFlags.Instance | BindingFlags.Public;
            if (scan == SignalRHubMethodsScan.DeclaredOnly) flags |= BindingFlags.DeclaredOnly;
            return type.GetMethods(flags).OrderBy(method => method.Name, StringComparer.Ordinal);
        }

        var contracts = scan == SignalRHubMethodsScan.IncludeInherited
            ? type.GetInterfaces().OrderBy(contract => contract.FullName, StringComparer.Ordinal).Prepend(type)
            : new[] { type };
        return contracts.SelectMany(contract => contract.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            .DistinctBy(method => (method.Name, string.Join(",", method.GetParameters().Select(parameter => parameter.ParameterType.AssemblyQualifiedName))))
            .OrderBy(method => method.Name, StringComparer.Ordinal);
    }

    private static bool IsFrameworkMethod(MethodInfo method)
    {
        static bool IsFrameworkType(Type? type) => type == typeof(object) || type == typeof(Hub)
            || (type is { IsGenericType: true } && type.GetGenericTypeDefinition() == typeof(Hub<>));
        return IsFrameworkType(method.DeclaringType) || IsFrameworkType(method.GetBaseDefinition().DeclaringType);
    }

    private static void AddOperation(
        OpenApiDocument document,
        DocumentFilterContext context,
        Type type,
        SignalRHubAttribute hub,
        MethodInfo method,
        SignalRMethodAttribute? attribute,
        string methodName,
        string path,
        string tag,
        NullabilityInfoContext nullability)
    {
        if (!document.Paths.TryGetValue(path, out var pathItem))
        {
            pathItem = new OpenApiPathItem { Operations = [] };
            document.Paths.Add(path, pathItem);
        }
        else if (pathItem.Operations?.TryGetValue(HttpMethod.Post, out var existing) is true)
        {
            throw new InvalidOperationException(
                $"SignalR operation '{type.FullName}.{method.Name}' conflicts with existing POST '{path}' ({existing.OperationId ?? existing.Summary ?? "unnamed operation"}).");
        }
        if (pathItem is OpenApiPathItem concretePath) concretePath.Operations ??= [];

        document.Tags ??= new HashSet<OpenApiTag>();
        if (!document.Tags.Any(existingTag => existingTag.Name == tag))
            document.Tags.Add(new OpenApiTag { Name = tag, Description = hub.Description });

        pathItem.Operations!.Add(HttpMethod.Post, new OpenApiOperation
        {
            OperationId = $"{type.FullName}_{methodName}",
            Summary = attribute?.Summary ?? methodName,
            Description = attribute?.Description,
            Tags = new HashSet<OpenApiTagReference> { new(tag, document) },
            RequestBody = CreateRequestBody(method, context, nullability),
            Responses = new OpenApiResponses { ["200"] = CreateResponse(method.ReturnType, context) }
        });
    }

    private static OpenApiRequestBody? CreateRequestBody(MethodInfo method, DocumentFilterContext context, NullabilityInfoContext nullability)
    {
        var properties = new Dictionary<string, IOpenApiSchema>();
        var required = new HashSet<string>();
        foreach (var parameter in method.GetParameters())
        {
            if (parameter.ParameterType == typeof(CancellationToken) || parameter.IsDefined(typeof(SignalRHiddenAttribute)))
                continue;

            properties.Add(parameter.Name!, context.SchemaGenerator.GenerateSchema(parameter.ParameterType, context.SchemaRepository));
            if (!parameter.IsOptional && !parameter.HasDefaultValue && nullability.Create(parameter).ReadState != NullabilityState.Nullable)
                required.Add(parameter.Name!);
        }
        if (properties.Count == 0) return null;

        return new OpenApiRequestBody
        {
            Description = "Descriptive named parameter wrapper for SignalR documentation; actual SignalR hub invocations pass arguments positionally in the 'arguments' array.",
            Required = required.Count != 0,
            Content = JsonContent(new OpenApiSchema { Type = JsonSchemaType.Object, Properties = properties, Required = required })
        };
    }

    private static OpenApiResponse CreateResponse(Type returnType, DocumentFilterContext context)
    {
        var response = new OpenApiResponse { Description = "Success" };
        if (returnType == typeof(void) || returnType == typeof(Task) || returnType == typeof(ValueTask)) return response;

        if (returnType.IsGenericType)
        {
            var definition = returnType.GetGenericTypeDefinition();
            if (definition == typeof(Task<>) || definition == typeof(ValueTask<>))
                returnType = returnType.GetGenericArguments()[0];
            if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
                returnType = returnType.GetGenericArguments()[0].MakeArrayType();
        }
        response.Content = JsonContent(context.SchemaGenerator.GenerateSchema(returnType, context.SchemaRepository));
        return response;
    }

    private static Dictionary<string, OpenApiMediaType> JsonContent(IOpenApiSchema schema) =>
        new() { [JSON_MEDIA_TYPE] = new OpenApiMediaType { Schema = schema } };
}
