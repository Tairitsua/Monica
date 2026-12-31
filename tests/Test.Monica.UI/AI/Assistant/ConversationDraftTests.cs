using Monica.AI.Assistant.UI.Conversation;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.UI.Routing;
using Xunit;

namespace Test.Monica.UI.AI.Assistant;

public sealed class ConversationDraftTests
{
    [Fact]
    public void BeforeFirstSession_OpeningAnotherViewRetainsEntrySettingsAndCaret()
    {
        var store = new ConversationDraftStore();
        var defaults = new ChatSessionDefaults("assistant", "compact", "From the product");
        var draft = store.Get(null, defaults, followPage: true);
        draft.Edit("review [$skills:ledger]", 4);
        var page = UIPageContext.For("jobs.executions", "Execution", new { instanceId = "original" });
        draft.SetPage(page);

        var expanded = store.Get(null, new("chat", "large", "From the workspace"), followPage: false);

        Assert.Same(draft, expanded);
        Assert.Equal(defaults, expanded.Defaults);
        Assert.Equal(4, expanded.Caret);
        Assert.Same(page, expanded.Resolve(null));
        store.Clear();
        Assert.Null(store.Find(null));
    }

    [Fact]
    public void Inquiry_PreservesExistingTextAttachmentAndObjectUntilTheUserChooses()
    {
        var draft = new ConversationDraft(new(), followPage: true);
        var first = UIPageContext.For("jobs.executions", "Earlier", new { instanceId = "first" });
        var second = UIPageContext.For("jobs.executions", "Later", new { instanceId = "second" });
        draft.SetPage(first);
        draft.Edit("notes", 2);
        var image = Image("original");
        draft.Attachments.Add(image);
        var incoming = new Inquiry("check this", second);

        draft.Stage(incoming);
        Assert.Same(first, draft.Resolve(second));
        draft.Dismiss();
        Assert.Equal("notes", draft.Text);
        Assert.Equal(2, draft.Caret);
        Assert.Same(first, draft.Resolve(second));
        draft.Stage(incoming);
        draft.Apply(append: true);
        Assert.Equal("notes\ncheck this", draft.Text);
        Assert.Same(second, draft.Resolve(first));
        draft.Stage(new("replacement", first));
        draft.Apply(append: false);
        Assert.Equal("replacement", draft.Text);
        Assert.Same(first, draft.Resolve(second));
        Assert.Same(image, Assert.Single(draft.Attachments));
        draft.SetPage(null);
        Assert.Null(draft.Resolve(second));
        draft.SetPage(null, follow: true);
        Assert.Same(second, draft.Resolve(second));
    }

    [Fact]
    public void Accept_TransfersOnlySubmittedAttachmentsAndNeverClearsNewerInput()
    {
        var draft = new ConversationDraft(new(), followPage: false);
        var first = Image("first");
        var next = Image("next");
        draft.Attachments.Add(first);
        draft.Edit("original", 8);
        var submitted = draft.Revision;

        draft.Edit("next", 2);
        draft.Attachments.Add(next);
        draft.Accept(submitted, [first], 3);

        Assert.Same(next, Assert.Single(draft.Attachments));
        Assert.Equal("next", draft.Text);
        Assert.Equal(2, draft.Caret);
        Assert.Equal([next, first], draft.Uncommitted(3));
        Assert.Same(next, Assert.Single(draft.Uncommitted(4)));
        draft.Accept(draft.Revision, [next], 4);
        Assert.Same(next, Assert.Single(draft.Uncommitted(4)));
        Assert.Empty(draft.Uncommitted(5));
        Assert.Empty(draft.Attachments);
        Assert.Equal("", draft.Text);
        Assert.Equal(0, draft.Caret);
    }

    private static ChatAttachmentReference Image(string id) => new()
    {
        Id = id, FileName = $"{id}.png", MediaType = "image/png", Kind = ChatAttachmentKind.Image
    };
}
