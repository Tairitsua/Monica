using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.UI.Routing;

namespace Monica.AI.Assistant.UI.Conversation;

internal enum PageMode { Detached, Follow, Pinned }

internal sealed record Inquiry(string Text, UIPageContext? Page);

/// <summary>One unsent input. A remounted editor cannot flush a previous editor's value into this draft.</summary>
internal sealed class ConversationDraft(ChatSessionDefaults defaults, bool followPage)
{
    internal ChatSessionDefaults Defaults { get; set; } = defaults;
    internal string Text { get; private set; } = "";
    internal int Caret { get; private set; }
    internal long Revision { get; private set; }
    internal long EditorVersion { get; private set; }
    internal List<ChatAttachmentReference> Attachments { get; } = [];
    private long _submittedAt;
    private readonly List<ChatAttachmentReference> _awaitingSave = [];
    internal PageMode Mode { get; private set; } = followPage ? PageMode.Follow : PageMode.Detached;
    internal UIPageContext? Pinned { get; private set; }
    internal Inquiry? Pending { get; private set; }

    internal void SetPage(UIPageContext? page, bool follow = false)
    {
        Pinned = page;
        Mode = page is not null ? PageMode.Pinned : follow ? PageMode.Follow : PageMode.Detached;
    }

    internal UIPageContext? Resolve(UIPageContext? current) => Mode == PageMode.Follow ? current : Pinned;

    internal void Edit(string text, int caret)
    {
        if (text != Text) Revision++;
        Text = text;
        Caret = Math.Clamp(caret, 0, text.Length);
    }

    internal void Stage(Inquiry inquiry)
    {
        Pending = inquiry;
        if (string.IsNullOrWhiteSpace(Text) && Attachments.Count == 0) Apply(append: false);
    }

    internal void Dismiss() => Pending = null;

    internal void Apply(bool append)
    {
        if (Pending is not { } inquiry) return;
        var text = append && Text.Length > 0 ? $"{Text}\n{inquiry.Text}" : inquiry.Text;
        Edit(text, text.Length);
        EditorVersion++;
        if (inquiry.Page is { } page) SetPage(page);
        Pending = null;
    }

    // A turn owns these exact attachments even if new text has already arrived.
    internal void Accept(long submittedRevision, IReadOnlyList<ChatAttachmentReference> submitted, long persistenceRevision)
    {
        // BeginTurn can succeed before the first checkpoint loses a write conflict.
        if (_submittedAt != persistenceRevision) _awaitingSave.Clear();
        _submittedAt = persistenceRevision;
        _awaitingSave.AddRange(submitted);
        foreach (var item in submitted) Attachments.Remove(item);
        if (Revision != submittedRevision) return;
        Edit("", 0);
        EditorVersion++;
    }

    internal IEnumerable<ChatAttachmentReference> Uncommitted(long persistenceRevision) =>
        _submittedAt == persistenceRevision ? Attachments.Concat(_awaitingSave) : Attachments;
}

/// <summary>Owned by the circuit, keyed by loaded objects so a reloaded transcript never inherits stale edits.</summary>
internal sealed class ConversationDraftStore
{
    private readonly Dictionary<ChatSession, ConversationDraft> _loaded = new(ReferenceEqualityComparer.Instance);
    private ConversationDraft? _initial;

    internal ConversationDraft? Find(ChatSession? session) =>
        session is null ? _initial : _loaded.GetValueOrDefault(session);

    internal ConversationDraft Get(ChatSession? session, ChatSessionDefaults defaults, bool followPage)
    {
        if (session is null) return _initial ??= new(defaults, followPage);
        if (!_loaded.TryGetValue(session, out var draft))
            _loaded.Add(session, draft = new(defaults, followPage));
        return draft;
    }

    internal void Bind(ChatSession created, ConversationDraft draft)
    {
        if (ReferenceEquals(draft, _initial)) _initial = null;
        _loaded[created] = draft;
    }

    internal IEnumerable<(string SessionId, ChatAttachmentReference Attachment)> Retire(
        Func<string, ChatSession?> loaded)
    {
        foreach (var session in _loaded.Keys.ToArray())
        {
            if (ReferenceEquals(loaded(session.SessionId), session)) continue;
            _loaded.Remove(session, out var draft);
            foreach (var attachment in draft!.Uncommitted(session.PersistenceRevision))
                yield return (session.SessionId, attachment);
        }
    }

    internal void Clear()
    {
        _initial = null;
        _loaded.Clear();
    }
}
