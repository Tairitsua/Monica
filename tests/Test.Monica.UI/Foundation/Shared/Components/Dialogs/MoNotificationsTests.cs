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
}
