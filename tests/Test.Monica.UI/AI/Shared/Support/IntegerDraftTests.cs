using AwesomeAssertions;
using Monica.AI.UI.Shared.Support;
using Monica.AI.UI.UIChat.Support;
using Xunit;

namespace Test.Monica.AI.UI.Shared.Support;

public sealed class IntegerDraftTests
{
    [Theory]
    [InlineData("12e")]
    [InlineData("--")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData(" ")]
    [InlineData("2147483648")]
    public void OptionalDraft_ShouldRetainInvalidTextUntilExplicitlyCleared(string text)
    {
        var draft = new IntegerDraft(optional: true) { Value = 32 };
        draft.Text = text;
        draft.IsValid.Should().BeFalse();
        draft.Text.Should().Be(text);

        draft.Text = string.Empty;
        draft.IsValid.Should().BeTrue();
        draft.Value.Should().BeNull();
    }

    [Fact]
    public void RequiredDraft_ShouldApplyBothBoundsToTypedAndLoadedValues()
    {
        var timeout = new IntegerDraft(maximum: 300);
        timeout.IsValid.Should().BeFalse();
        timeout.Value = 301;
        timeout.IsValid.Should().BeFalse();
        timeout.Text = "300";
        timeout.Value.Should().Be(300);
        timeout.Text = "1";
        timeout.Value.Should().Be(1);

        var budget = new IntegerDraft(minimum: 1024, optional: true) { Text = "1023" };
        budget.IsValid.Should().BeFalse();
        budget.Text = "1024";
        budget.Value.Should().Be(1024);
    }

    [Fact]
    public void Compaction_ShouldKeepFractionalThresholdAndRequireOutputBelowContextLimit()
    {
        var draft = new CompactionDraft();
        draft.Reset(.825, 4, null);
        draft.IsValid(1024).Should().BeTrue();
        draft.Threshold.Should().Be(.825);
        draft.Output.Text = "1024";
        draft.IsValid(1024).Should().BeFalse();
        draft.IsValid(1025).Should().BeTrue();
        draft.Output.Text = "12e";
        draft.IsValid(null).Should().BeFalse();
        draft.Reset(.8, 1, null);
        draft.ThresholdPercent = "100";
        draft.IsValid(null).Should().BeFalse();
        draft.ThresholdPercent = "99";
        draft.IsValid(null).Should().BeTrue();
    }
}
