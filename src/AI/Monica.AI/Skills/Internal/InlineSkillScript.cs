using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Monica.AI.Services.Support;

namespace Monica.AI.Skills.Internal;

internal sealed class InlineSkillScript(AIFunction function) : AgentSkillScript(function.Name, function.Description)
{
    /// <inheritdoc />
    public override JsonElement? ParametersSchema => function.JsonSchema;

    /// <inheritdoc />
    public override async Task<object?> RunAsync(
        AgentSkill skill,
        JsonElement? arguments,
        IServiceProvider? serviceProvider,
        CancellationToken cancellationToken = default)
    {
        var functionArguments = CreateFunctionArguments(arguments, serviceProvider);

        try
        {
            return await function.InvokeAsync(functionArguments, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ToolInvocationErrorResult.Create(Name, functionArguments, ex);
        }
    }

    private static AIFunctionArguments CreateFunctionArguments(
        JsonElement? arguments,
        IServiceProvider? serviceProvider)
    {
        if (arguments is null
            || arguments.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return new AIFunctionArguments { Services = serviceProvider };
        }

        if (arguments.Value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException(
                $"Inline skill scripts expect a JSON object but received '{arguments.Value.ValueKind}'.");
        }

        var values = arguments.Value
            .EnumerateObject()
            .ToDictionary(static property => property.Name, static property => (object?)property.Value);
        return new AIFunctionArguments(values) { Services = serviceProvider };
    }
}
