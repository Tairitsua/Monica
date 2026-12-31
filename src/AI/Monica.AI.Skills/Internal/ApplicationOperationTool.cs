using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.Core.XmlDocumentation.Abstractions;

namespace Monica.AI.Skills.Internal;

/// <summary>Binds the generated contract once. Dispatch still goes through the application's typed client boundary.</summary>
internal abstract class ApplicationOperationTool : AIFunction
{
    private readonly ParameterInfo[] _inputs;
    private readonly string _operationId;

    internal static ToolDisposition Classify(ApplicationOperationDefinition operation)
    {
        if (operation.PublicHttpBinding?.ParameterSources.Contains(OperationParameterSource.Form) == true ||
            operation.ContractMethod!.GetParameters().Any(p => typeof(Stream).IsAssignableFrom(p.ParameterType)))
            return ToolDisposition.UnsupportedInput;
        var type = operation.ContractMethod.ReturnType;
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(Task<>))
            return ToolDisposition.UnsupportedOutput;
        var result = type.GetGenericArguments()[0];
        if (result.GetGenericArguments().Any(t => t.FullName == "Monica.Application.FileDownload" ||
            typeof(Stream).IsAssignableFrom(t) || t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>)))
            return ToolDisposition.UnsupportedOutput;
        return result.GetInterfaces().Any(i => i.IsGenericType &&
            i.GetGenericTypeDefinition() == typeof(IRemoteResultEnvelope<>) && i.GetGenericArguments()[0] == result)
            ? ToolDisposition.Published : ToolDisposition.UnsupportedOutput;
    }

    internal static ApplicationOperationTool Create(ApplicationOperationDefinition operation, string name,
        JsonSerializerOptions json, IXmlDocumentationService docs)
    {
        var result = operation.ContractMethod!.ReturnType.GetGenericArguments()[0];
        return (ApplicationOperationTool)Activator.CreateInstance(typeof(Contract<>).MakeGenericType(result),
            operation, name, json, docs)!;
    }

    private ApplicationOperationTool(ApplicationOperationDefinition operation, string name,
        JsonSerializerOptions json, IXmlDocumentationService docs)
    {
        _operationId = operation.OperationId;
        var method = operation.ContractMethod!;
        _inputs = method.GetParameters().Where(p => p.ParameterType != typeof(CancellationToken)).ToArray();
        Name = name;
        JsonSerializerOptions = json;
        Description = SkillDescriptionResolver.ResolveMethod(method, docs);
        JsonSchema = AIJsonUtilities.CreateFunctionJsonSchema(method, serializerOptions: json,
            inferenceOptions: new AIJsonSchemaCreateOptions
            {
                IncludeParameter = p => p.ParameterType != typeof(CancellationToken),
                ParameterDescriptionProvider = p => SkillDescriptionResolver.ResolveParameter(p, docs)
            });
        ReturnJsonSchema = AIJsonUtilities.CreateJsonSchema(method.ReturnType.GetGenericArguments()[0], serializerOptions: json);
    }

    public override string Name { get; }
    public override string Description { get; }
    public override JsonElement JsonSchema { get; }
    public override JsonElement? ReturnJsonSchema { get; }
    public override JsonSerializerOptions JsonSerializerOptions { get; }

    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var values = new object?[_inputs.Length];
        for (var index = 0; index < _inputs.Length; index++)
        {
            var input = _inputs[index];
            if (!arguments.TryGetValue(input.Name!, out var value))
            {
                if (!input.HasDefaultValue) throw new ArgumentException($"Missing argument '{input.Name}'.");
                values[index] = input.DefaultValue;
                continue;
            }
            var json = value is JsonElement element ? element : JsonSerializer.SerializeToElement(value, JsonSerializerOptions);
            values[index] = json.Deserialize(input.ParameterType, JsonSerializerOptions);
        }
        return ExecuteAsync(arguments.Services!.GetRequiredService<IApplicationApiInvoker>(), _operationId, values, cancellationToken);
    }

    protected abstract ValueTask<object?> ExecuteAsync(IApplicationApiInvoker invoker, string id, object?[] values, CancellationToken ct);

    private sealed class Contract<TResult>(ApplicationOperationDefinition operation, string name,
        JsonSerializerOptions json, IXmlDocumentationService docs) : ApplicationOperationTool(operation, name, json, docs)
        where TResult : class, IRemoteResultEnvelope<TResult>
    {
        protected override async ValueTask<object?> ExecuteAsync(IApplicationApiInvoker invoker, string id, object?[] values, CancellationToken ct)
        {
            var result = await invoker.InvokeAsync<TResult>(id, values, ct);
            if (result.IsFailure()) throw new InvalidOperationException(result.Message ?? result.Status.ToString());
            return JsonSerializer.SerializeToElement(result, JsonSerializerOptions);
        }
    }
}
