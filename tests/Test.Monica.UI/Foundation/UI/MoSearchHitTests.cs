using Monica.UI.Shared.Components.Visual;
using Xunit;

namespace Test.Monica.UI;

public sealed class MoSearchHitTests
{
    [Fact]
    public void Highlight_ShouldMatchLongestTokenAtEachPositionAndPreserveOriginalText()
    {
        var parts = MoSearchHit.Highlight("<A&b> AbC ab", ["ab", "abc", "&", ""]).ToArray();

        Assert.Equal("<A&b> AbC ab", string.Concat(parts.Select(part => part.Text)));
        Assert.Equal(["&", "AbC", "ab"], parts.Where(part => part.Match).Select(part => part.Text));
    }
}
