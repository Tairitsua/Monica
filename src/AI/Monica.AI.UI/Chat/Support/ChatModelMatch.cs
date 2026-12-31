using Monica.AI.Assistant.UI.Conversation;
using Monica.AI.Chat.Models;
using Monica.AI.Chat.Services;
using Monica.AI.Configuration.Models;
using Monica.AI.Models;

namespace Monica.AI.UI.Chat.Support;

/// <summary>Projects the same input, output and attachment requirements in both model pickers.</summary>
internal readonly record struct ChatModelMatch(long Input, int Output, int? ContextOverride,
    bool Image, bool Document, bool Tools, bool Partial)
{
    internal static ChatModelMatch Create(ChatContextUsage? usage, int? output, int? contextOverride,
        string text, IReadOnlyList<ChatAttachmentReference> attachments) =>
        new((long)(usage?.EstimatedNextInputTokens ?? 0) + (text.Length == 0 ? 0 : 4L + ChatContextEstimator.EstimateText(text)),
            output ?? 0, contextOverride,
            attachments.Any(a => a.Kind == ChatAttachmentKind.Image),
            attachments.Any(a => a.Kind == ChatAttachmentKind.Document && !a.HasExtractedText),
            AgentCapabilityReferenceTokenSyntax.Parse(text).Any(part => part.Kind is not null),
            usage?.HasUnestimatedAttachments == true || attachments.Count > 0);

    internal string? Issue(LLMModelInfo model) =>
        Check(model.ContextWindow, model.MaxOutputTokens, model.SupportsImage, model.SupportsDocuments, model.SupportsTools);

    internal string? Issue(AIModelConfiguration model) =>
        Check(model.ContextWindow, model.MaxOutputTokens, model.SupportsImage, model.SupportsDocuments, model.SupportsTools);

    private string? Check(int? window, int? maxOutput, bool? image, bool? document, bool? tools)
    {
        if (Image && image is false) return "Match:Image";
        if (Document && document is false) return "Match:Document";
        if (Tools && tools is false) return "Match:Tools";
        if (Output > maxOutput) return "Match:Output";
        if (Input + Output >= Math.Min(window ?? int.MaxValue, ContextOverride ?? int.MaxValue)) return "Match:Context";
        if (window is null || (Output > 0 && maxOutput is null) || (Image && image is null) ||
            (Document && document is null) || (Tools && tools is null)) return "Match:Unknown";
        return null;
    }
}
