using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Monica.ApplicationModel.Abstractions;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.SignalR.Annotations;
using Monica.SignalR.Models;
using Monica.WebApi.Swagger.Services.Support;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Monica.SignalR.Services.Support;

/// <summary>Generates documentation-only operations after applying document and concrete hub admission rules.</summary>
internal sealed class SignalRSwaggerDocumentTransformer(
    SignalRSwaggerOptions options,
    OpenApiOptions openApiOptions,
    ITypeActivationPolicy activation,
    ILogger<SignalRSwaggerDocumentTransformer> logger) : IOpenApiDocumentTransformer
{
    private const string JSON_MEDIA_TYPE = "application/json";

    public async Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        var nullability = new NullabilityInfoContext();
        foreach (var type in options.Assemblies.SelectMany(ReadTypes).OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            if (!type.IsVisible || type.ContainsGenericParameters || !(type.IsClass || type.IsInterface)
                || type.GetCustomAttribute<SignalRHubAttribute>(inherit: false) is not { } hub) continue;

            var candidateDocuments = hub.DocumentNames ?? options.DocumentNames;
            if (candidateDocuments is { Length: > 0 }
                && !candidateDocuments.Contains(context.DocumentName, StringComparer.OrdinalIgnoreCase)) continue;

            var concreteHub = !type.IsAbstract && typeof(Hub).IsAssignableFrom(type);
            var routeConcreteHub = concreteHub && activation is IApplicationModel;
            if (concreteHub && activation.GetActivation(type, TypeActivationKind.Endpoint) == ActivationMode.Disabled)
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
                if (!openApiOptions.ShouldInclude(new ApiDescription
                    {
                        RelativePath = path,
                        HttpMethod = HttpMethods.Post,
                        GroupName = hub.DocumentNames is not null || !routeConcreteHub ? context.DocumentName : tag,
                        ActionDescriptor = new ActionDescriptor { EndpointMetadata = [new HubMetadata(type), method] }
                    })) continue;

                // Filter before generating schemas, tags or paths so excluded roles and methods leave no evidence.
                await AddOperation(document, context, type, hub, method, attribute, methodName, path, tag, nullability,
                    cancellationToken);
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

    private async Task AddOperation(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        Type type,
        SignalRHubAttribute hub,
        MethodInfo method,
        SignalRMethodAttribute? attribute,
        string methodName,
        string path,
        string tag,
        NullabilityInfoContext nullability,
        CancellationToken cancellationToken)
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
            RequestBody = await CreateRequestBody(document, method, context, nullability, cancellationToken),
            Responses = new OpenApiResponses { ["200"] = await CreateResponse(document, method.ReturnType, context, cancellationToken) },
            Extensions = new Dictionary<string, IOpenApiExtension>
            {
                ["x-monica-documentation-only"] = new JsonNodeExtension(JsonValue.Create(true)),
                ["x-monica-transport"] = new JsonNodeExtension(JsonValue.Create("signalr"))
            }
        });
    }

    private async Task<OpenApiRequestBody?> CreateRequestBody(OpenApiDocument document, MethodInfo method,
        OpenApiDocumentTransformerContext context, NullabilityInfoContext nullability, CancellationToken cancellationToken)
    {
        var properties = new Dictionary<string, IOpenApiSchema>();
        var required = new HashSet<string>();
        foreach (var parameter in method.GetParameters())
        {
            if (parameter.ParameterType == typeof(CancellationToken) || parameter.IsDefined(typeof(SignalRHiddenAttribute)))
                continue;

            var parameterSchema = await CreateSchema(document, parameter.ParameterType, context, cancellationToken);
            var isNullable = nullability.Create(parameter).ReadState == NullabilityState.Nullable;
            if (isNullable && (parameterSchema.Type & JsonSchemaType.Null) != JsonSchemaType.Null)
                parameterSchema = new OpenApiSchema { OneOf = [new OpenApiSchema { Type = JsonSchemaType.Null }, parameterSchema] };
            properties.Add(parameter.Name!, parameterSchema);
            if (!parameter.IsOptional && !parameter.HasDefaultValue && !isNullable)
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

    private async Task<OpenApiResponse> CreateResponse(OpenApiDocument document, Type returnType,
        OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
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
        response.Content = JsonContent(await CreateSchema(document, returnType, context, cancellationToken));
        return response;
    }

    private Task<IOpenApiSchema> CreateSchema(OpenApiDocument document, Type type,
        OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        var json = context.ApplicationServices.GetRequiredService<IOptions<HttpJsonOptions>>().Value.SerializerOptions;
        var id = openApiOptions.CreateSchemaReferenceId(json.GetTypeInfo(type));
        return OpenApiSchemaComponentHelper.GetOrCreateAsync(document, id,
            () => context.GetOrCreateSchemaAsync(type, parameterDescription: null, cancellationToken));
    }

    private static Dictionary<string, OpenApiMediaType> JsonContent(IOpenApiSchema schema) =>
        new() { [JSON_MEDIA_TYPE] = new OpenApiMediaType { Schema = schema } };
}
