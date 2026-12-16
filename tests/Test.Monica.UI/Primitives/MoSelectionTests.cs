using Monica.UI.Primitives;
using Xunit;

namespace Test.Monica.UI.Primitives;

public sealed class MoSelectionTests
{
    private static readonly MoChoice<int> Original = new("first", "First", 1);
    private static readonly MoChoice<int> Second = new("second", "Second", 2);

    [Fact]
    public void Capture_WhenCatalogChanged_ShouldRejectThePreviouslyValidDraftAndWithdrawnChoice()
    {
        var draft = new MoSelection<int>([Original, Second], Original.Key);
        var seen = draft.Revision;

        draft.ReplaceChoices([Original]);

        Assert.False(draft.TrySelect(Second.Key, seen));
        Assert.Null(draft.Capture(Original.Key, seen));
        Assert.Null(draft.Capture(Second.Key, draft.Revision));
        Assert.Same(Original, draft.Capture(Original.Key, draft.Revision));
    }

    [Fact]
    public void ReplaceChoices_WhenCurrentChoiceIsRemoved_ShouldPreserveTheDraftUntilExplicitlyChanged()
    {
        var draft = new MoSelection<int>([Original, Second], Second.Key);
        draft.ReplaceChoices([Original]);

        Assert.Equal(Second.Key, draft.Key);
        Assert.Equal(Second.Label, draft.Label);
        Assert.Null(draft.Current);
        Assert.Null(draft.Capture(Second.Key, draft.Revision));
        Assert.True(draft.TrySelect(Original.Key, draft.Revision));
        Assert.Same(Original, draft.Capture(Original.Key, draft.Revision));
    }

    [Fact]
    public void TrySelect_WhenAnotherSelectionWins_ShouldInvalidateDelayedInputsEvenAfterReturningToTheSameKey()
    {
        var draft = new MoSelection<int>([Original, Second], Original.Key);
        var seen = draft.Revision;

        Assert.True(draft.TrySelect(Second.Key, seen));
        Assert.False(draft.TrySelect(Original.Key, seen));
        Assert.Null(draft.Capture(Original.Key, draft.Revision));
        Assert.True(draft.TrySelect(Original.Key, draft.Revision));
        Assert.Null(draft.Capture(Original.Key, seen));
    }

    [Fact]
    public void ReplaceChoices_WhenLabelsOrAvailabilityChange_ShouldRevalidateAgainstTheNewSnapshot()
    {
        var draft = new MoSelection<int>([Original, Second], Original.Key);
        var disabled = Original with { Label = "First updated", Disabled = true };
        draft.ReplaceChoices([disabled, Second]);
        Assert.Equal(disabled.Label, draft.Label);
        Assert.False(draft.TrySelect(disabled.Key, draft.Revision));
        Assert.Null(draft.Capture(disabled.Key, draft.Revision));

        var stable = draft.Revision;
        draft.ReplaceChoices(draft.Choices);
        Assert.Equal(stable, draft.Revision);
        draft.Reset(null);
        Assert.Null(draft.Capture(null, draft.Revision));
        Assert.False(draft.TrySelect(Second.Key, stable));
    }

    [Fact]
    public void ReplaceChoices_WhenAKeyIsAmbiguous_ShouldNotReplaceTheAcceptedCatalog()
    {
        var draft = new MoSelection<int>([Second], Second.Key);
        var seen = draft.Revision;
        Assert.Throws<ArgumentException>(() => draft.ReplaceChoices([Original, Original]));
        Assert.Same(Second, draft.Capture(Second.Key, seen));
    }
}
