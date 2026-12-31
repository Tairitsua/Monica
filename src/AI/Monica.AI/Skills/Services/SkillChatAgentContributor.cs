using Monica.AI.Abstractions;
using Monica.AI.Chat.Models;

namespace Monica.AI.Skills.Services;

/// <summary>Contributes enabled skills and the policy for the SDK's shared script runner.</summary>
internal sealed class SkillChatAgentContributor(MonicaAgentSkillsProviderFactory providerFactory)
    : IAIChatAgentContributor
{
    public ValueTask ContributeAsync(
        AIChatAgentContributionContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var provider = providerFactory.CreateProvider(context.CapabilityState, context.AccessMode == ChatAccessMode.ReadOnly);
        context.AddSkillsProvider(provider, providerFactory.CanAutoApproveScript);
        return ValueTask.CompletedTask;
    }
}
