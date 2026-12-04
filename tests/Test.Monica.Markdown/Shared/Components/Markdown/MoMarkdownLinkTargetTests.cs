using AwesomeAssertions;
using Monica.UI.Shared.Components.Markdown;

namespace Test.Monica.Markdown;

public sealed class MoMarkdownLinkTargetTests
{
    [Theory]
    [InlineData("javascript:opaque")]
    [InlineData("JavaScript:opaque")]
    [InlineData("data:text/plain,opaque")]
    [InlineData("vbscript:opaque")]
    [InlineData("java\tscript:opaque")]
    [InlineData(" javascript:opaque")]
    [InlineData("\u0001javascript:opaque")]
    public void IsAllowed_WhenSchemeIsNotHttpOrHttps_ShouldReturnFalse(string url)
        => MoMarkdownLinkTarget.IsAllowed(url).Should().BeFalse();

    [Theory]
    [InlineData("http://example.test/page")]
    [InlineData("https://example.test/page")]
    [InlineData("/docs/page")]
    [InlineData("../other.md")]
    [InlineData("#section")]
    public void IsAllowed_WhenHttpHttpsOrRelativeReference_ShouldReturnTrue(string url)
        => MoMarkdownLinkTarget.IsAllowed(url).Should().BeTrue();
}
