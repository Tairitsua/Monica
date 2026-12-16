using AwesomeAssertions;
using Xunit;
using Monica.Markdown.UI.UIMarkdown.Models;

namespace Test.Monica.Markdown.UIMarkdown.Support;

public sealed class MarkdownViewerLocationTests
{
    [Theory]
    [InlineData("https://localhost/", "/markdown-docs")]
    [InlineData("https://localhost/lab/", "/lab/markdown-docs")]
    public void ViewerLocation_UnderApplicationBase_PreservesRouteAndState(string baseUri, string expectedPath)
    {
        var location = new MarkdownViewerLocation("a+b", "guide/start here.md", "标题 #1", "zh-CN")
        {
            TreeFilter = "a & b",
            SearchHit = "重点"
        };

        var resolved = new Uri(new Uri(baseUri), location.ToRelativeUri());

        resolved.AbsolutePath.Should().Be(expectedPath);
        MarkdownViewerLocation.FromAbsoluteUri(resolved.AbsoluteUri).Should().Be(location);
    }

    [Theory]
    [InlineData("next.md#hello", "guide/next.md", "hello")]
    [InlineData("#anchor%20one", "guide/start.md", "anchor one")]
    public void DocumentLink_InLanguageRoot_KeepsDocumentAndHeadingUnderHostPath(
        string authored, string expectedDocument, string expectedAnchor)
    {
        var href = MarkdownViewerLocation.TryResolveDocumentLink("docs", "en-US/guide/start.md", "en-US", authored);

        var target = new Uri(new Uri("https://localhost/lab/"), href);
        target.AbsolutePath.Should().Be("/lab/markdown-docs");
        MarkdownViewerLocation.FromAbsoluteUri(target.AbsoluteUri)
            .Should().Be(new MarkdownViewerLocation("docs", expectedDocument, expectedAnchor, "en-US"));
    }

    [Theory]
    [InlineData("/outside.md")]
    [InlineData("https://example.invalid/outside.md")]
    [InlineData("../../outside.md")]
    public void DocumentLink_OutsideLanguageRoot_DoesNotRewrite(string href)
    {
        MarkdownViewerLocation.TryResolveDocumentLink("docs", "en-US/guide/start.md", "en-US", href)
            .Should().BeNull();
    }
}
