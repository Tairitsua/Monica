using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.UI.Shared.Components.Dialogs;

public sealed class MoNotificationsTests
{
    [Fact]
    public void Publish_WhenMessagesRepeat_ShouldDismissByIdentityAndBoundTheQueue()
    {
        var notices = new MoNotifications();
        notices.Publish("Repeated");
        var first = Assert.Single(notices.Active);
        notices.Publish("Repeated");
        notices.Dismiss(first);
        var second = Assert.Single(notices.Active);
        Assert.NotSame(first, second);

        for (var index = 1; index <= 6; index++) notices.Publish($"Item {index}");
        notices.Dismiss(second);
        Assert.Equal(["Item 2", "Item 3", "Item 4", "Item 5", "Item 6"], notices.Active.Select(x => x.Message));
    }

    [Fact]
    public void Display_WhenModalsAreNested_ShouldTransferOnlyToTheActiveOutlet()
    {
        var notices = new MoNotifications();
        Action root = () => { };
        Action editor = () => { };
        Action confirmation = () => { };
        notices.Attach(root, modal: false);
        notices.Publish("Failed", MoNoticeKind.Error);
        var notice = Assert.Single(notices.For(root));

        notices.Attach(editor, modal: true);
        notices.Attach(confirmation, modal: true);

        Assert.Empty(notices.For(root));
        Assert.Empty(notices.For(editor));
        Assert.Same(notice, Assert.Single(notices.For(confirmation)));
        notices.Detach(editor);
        Assert.Same(notice, Assert.Single(notices.For(confirmation)));
        notices.Detach(confirmation);
        Assert.Same(notice, Assert.Single(notices.For(root)));
        notices.Detach(root);
        Assert.Empty(notices.For(root));
    }

    [Fact]
    public void Display_WhenAnotherDialogOpens_ShouldLeaveEarlierSuccessAtItsOriginalOutlet()
    {
        var notices = new MoNotifications();
        Action root = () => { };
        Action editor = () => { };
        Action confirmation = () => { };
        notices.Attach(root, modal: false);
        notices.Publish("Saved", MoNoticeKind.Success);
        var saved = Assert.Single(notices.For(root));
        notices.Attach(editor, modal: true);
        Assert.Empty(notices.For(editor));
        Assert.Same(saved, Assert.Single(notices.For(root)));

        notices.Publish("Checking");
        notices.Attach(confirmation, modal: true);
        Assert.Empty(notices.For(confirmation));
        Assert.Equal("Checking", Assert.Single(notices.For(editor)).Message);
        notices.Dismiss(saved);
        Assert.Empty(notices.For(root));

        notices.Detach(confirmation);
        notices.Detach(editor);
        Assert.Equal("Checking", Assert.Single(notices.For(root)).Message);
        Assert.Empty(notices.For(editor));
    }

    [Fact]
    public void Publish_WhenEvictingABackgroundNotice_ShouldRefreshItsOwner()
    {
        var notices = new MoNotifications();
        var refreshes = 0;
        Action root = () => refreshes++;
        Action editor = () => { };
        notices.Publish("Before mount");
        notices.Attach(root, modal: false);
        notices.Attach(editor, modal: true);
        Assert.Equal("Before mount", Assert.Single(notices.For(root)).Message);
        var before = refreshes;
        for (var i = 0; i < 5; i++) notices.Publish($"Notification {i}");

        Assert.Equal(before + 1, refreshes);
        Assert.Empty(notices.For(root));
        Assert.Equal(5, notices.For(editor).Count);
    }
}
