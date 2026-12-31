using System.Text;
using Monica.AI.Models;

namespace Monica.AI.Assistant.UI;

/// <summary>Builds a portable text record from the visible conversation and its original, redacted execution ledger.</summary>
public static class InvestigationBrief
{
    /// <summary>Includes user questions, answers, observed tool calls and resolved targets. Never includes system instructions.</summary>
    public static string Format(ChatSession session)
    {
        var text = new StringBuilder().Append("# ").AppendLine(session.Title);
        foreach (var turn in session.Turns)
        {
            text.AppendLine().Append("## ").AppendLine(turn.UserMessage.Content);
            text.AppendLine(turn.AssistantMessage?.Content);
            foreach (var step in turn.Steps.Where(s => s.Tool is not null))
            {
                var tool = step.Tool!;
                text.Append("- #").Append(step.Sequence).Append(' ').Append(step.Id).Append(' ')
                    .Append((step.CompletedAt ?? step.StartedAt).ToString("O")).Append(' ')
                    .Append(tool.Name).Append(' ').AppendLine(step.Status.ToString());
                if (tool.Link is { } link)
                    text.Append("  ").Append(link.Destination).Append(' ').Append(link.Parameters)
                        .Append(' ').Append(link.Outcome).AppendLine(link.SourceStepId is { } source ? $" → {source}" : "");
                else
                    text.Append("  ").AppendLine(tool.Arguments);
                if (step.Error is not null) text.Append("  ").AppendLine(step.Error);
            }
        }
        return text.ToString();
    }
}
