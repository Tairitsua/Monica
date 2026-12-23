using System.Text;
using Microsoft.AspNetCore.Components.Forms;
using Monica.AI.UI.KnowledgeBase.Components;
using NSubstitute;
using Xunit;

namespace Test.Monica.AI.UI.KnowledgeBase.Components;

public sealed class KnowledgeSourceFileTests
{
    [Theory]
    [InlineData("manual.PDF", "application/octet-stream")]
    [InlineData("manual.pdf", "text/plain")]
    [InlineData("archive.zip", "application/zip")]
    public async Task ReadTextAsync_WhenNameIsUnsupported_ShouldRejectSelectionAndManualSubmission(string name, string contentType)
    {
        var file = Substitute.For<IBrowserFile>();
        file.Name.Returns(name);
        file.ContentType.Returns(contentType);

        Assert.False(KnowledgeSourceFile.SupportsName(name));
        Assert.Null(await KnowledgeSourceFile.ReadTextAsync(file, TestContext.Current.CancellationToken));
        file.DidNotReceive().OpenReadStream(Arg.Any<long>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReadTextAsync_WhenBrowserReportsPdfUnderTextName_ShouldRejectBeforeOpening()
    {
        var file = Substitute.For<IBrowserFile>();
        file.Name.Returns("manual.txt");
        file.ContentType.Returns("Application/PDF");

        Assert.Null(await KnowledgeSourceFile.ReadTextAsync(file, TestContext.Current.CancellationToken));
        file.DidNotReceive().OpenReadStream(Arg.Any<long>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("note.md")]
    [InlineData("note.MARKDOWN")]
    [InlineData("note.txt")]
    public async Task ReadTextAsync_WhenFileIsSourceText_ShouldPreserveContentAndCloseStream(string name)
    {
        const string TEXT = "  Notes\r\n知识库\n";
        var ct = TestContext.Current.CancellationToken;
        var file = Substitute.For<IBrowserFile>();
        file.Name.Returns(name);
        file.ContentType.Returns("text/plain");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(TEXT));
        file.OpenReadStream(10 * 1024 * 1024, ct).Returns(stream);

        Assert.True(KnowledgeSourceFile.SupportsName(name));
        Assert.Equal(TEXT, await KnowledgeSourceFile.ReadTextAsync(file, ct));
        Assert.False(stream.CanRead);
    }
}
