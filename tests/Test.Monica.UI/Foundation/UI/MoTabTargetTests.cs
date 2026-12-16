using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.UI;

public sealed class MoTabTargetTests
{
    [Fact]
    public void Matches_WhenKeyedTabMoves_ShouldFollowTheKeyAndIgnoreTheOldPosition()
    {
        var target = new MoTabTarget(1, 42, "Messages");

        Assert.True(target.Matches(0, 42, "Updated", false));
        Assert.False(target.Matches(1, 17, "Messages", false));
        Assert.False(target.Matches(1, null, "Messages", false));
        Assert.False(target.Matches(0, 42, "Updated", true));
    }

    [Fact]
    public void Matches_WhenDeclarationsRefresh_ShouldOnlyAcceptTheSameEnabledUnkeyedSlot()
    {
        var target = new MoTabTarget(1, null, "Messages");

        Assert.True(target.Matches(1, null, "Messages", false));
        Assert.False(target.Matches(1, null, "Messages", true));
        Assert.False(target.Matches(0, null, "Messages", false));
        Assert.False(target.Matches(1, null, "Summary", false));
        Assert.False(target.Matches(1, 42, "Messages", false));
    }
}
