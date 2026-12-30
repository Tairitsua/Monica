using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Monica.AI.Skills.Internal;

internal sealed class InlineSkillResource(AIFunction function) : AgentSkillResource(function.Name, function.Description)
{
    /// <inheritdoc />
    public override async Task<object?> ReadAsync(
        IServiceProvider? serviceProvider = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await function.InvokeAsync(
                new AIFunctionArguments { Services = serviceProvider },
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return $"Error: Failed to read resource '{Name}'. {ex.GetType().Name}: {ex.Message}";
        }
    }
}
