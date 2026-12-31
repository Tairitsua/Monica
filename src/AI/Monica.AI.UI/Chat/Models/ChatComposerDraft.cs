using Monica.AI.Chat.Models;

namespace Monica.AI.UI.Chat.Models;

/// <summary>Unsent editor state tied to one loaded conversation in the current circuit.</summary>
public sealed class ChatComposerDraft
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Monica.AI.Models.ChatSession, ChatComposerDraft> DRAFTS = new();

    internal static ChatComposerDraft? For(Monica.AI.Models.ChatSession? session) =>
        session is null ? null : DRAFTS.GetOrCreateValue(session);

    internal string Text { get; set; } = string.Empty;
    internal int Caret { get; set; }
    internal List<ChatAttachmentReference> Attachments { get; } = [];
}
