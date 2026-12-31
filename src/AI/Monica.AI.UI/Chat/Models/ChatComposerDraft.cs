using Monica.AI.Chat.Models;

namespace Monica.AI.UI.Chat.Models;

/// <summary>Unsent editor state tied to one loaded conversation in the current circuit.</summary>
public sealed class ChatComposerDraft
{
    internal string Text { get; set; } = string.Empty;
    internal int Caret { get; set; }
    internal List<ChatAttachmentReference> Attachments { get; } = [];
}
