using Monica.AI.Chat.Models;

namespace Monica.AI.Assistant.UI.Conversation;

/// <summary>Stable position of one actual tool step before grouping or filtering.</summary>
public sealed record TurnCall(int Number, ChatExecutionStep Step)
{
    internal bool Failed => Step.Status is ChatExecutionStatus.Failed or ChatExecutionStatus.Interrupted;
}
