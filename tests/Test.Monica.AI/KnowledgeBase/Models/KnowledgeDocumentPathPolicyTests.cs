using Monica.AI.KnowledgeBase.Models;

namespace Test.Monica.AI.KnowledgeBase.Models;

public sealed class KnowledgeDocumentPathPolicyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" note.md")]
    [InlineData("note.md ")]
    [InlineData("\tnote.md")]
    [InlineData("note.md\r")]
    [InlineData("note.md\n")]
    [InlineData("a\u0000b.md")]
    [InlineData("a\u0085b.md")]
    [InlineData("a\u007fb.md")]
    [InlineData("a\\note.md")]
    [InlineData("/note.md")]
    [InlineData("note.md/")]
    [InlineData("C:note.md")]
    [InlineData("c:/note.md")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("folder/./note.md")]
    [InlineData("folder/../note.md")]
    [InlineData("folder//note.md")]
    [InlineData("folder /note.md")]
    [InlineData("folder/ note.md")]
    [InlineData("folder/\u00a0note.md")]
    public void NormalizeRelativePath_WhenInvalid_ShouldRejectWithoutRepair(string? path)
    {
        var error = Assert.Throws<ArgumentException>(() => KnowledgeDocumentPathPolicy.NormalizeRelativePath(path));
        Assert.Equal("documentPath", error.ParamName);
    }

    [Fact]
    public void NormalizeRelativePath_WhenSurrogateIsUnpaired_ShouldReject()
    {
        string[] paths = ["\ud800.md", "a\udc00.md", "a/\ud800", "a\ud800/b.md"];
        foreach (var path in paths)
        {
            Assert.Throws<ArgumentException>(() => KnowledgeDocumentPathPolicy.NormalizeRelativePath(path));
        }
    }

    [Theory]
    [InlineData("report")]
    [InlineData("doc:1.md")]
    [InlineData("CON.md")]
    [InlineData("guides/start here/Intro.MD")]
    [InlineData("\u77e5\u8bc6\u5e93/\U0001f600.md")]
    public void NormalizeRelativePath_WhenValid_ShouldPreserveExactSpelling(string path)
        => Assert.Equal(path, KnowledgeDocumentPathPolicy.NormalizeRelativePath(path));

    [Fact]
    public void NormalizeRelativePath_WhenUnicodeUppercaseMappingsOverlap_ShouldKeepDistinctIdentities()
    {
        var longS = KnowledgeDocumentPathPolicy.NormalizeRelativePath("\u017f.md");
        var asciiS = KnowledgeDocumentPathPolicy.NormalizeRelativePath("S.md");

        Assert.NotEqual(longS, asciiS);
        Assert.False(string.Equals(longS, asciiS, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("folder/note.md")]
    [InlineData("folder\\note.md")]
    [InlineData("C:note.md")]
    [InlineData(" note.md")]
    [InlineData("note.md\t")]
    [InlineData(".")]
    [InlineData("..")]
    public void NormalizeUploadedFileName_WhenNotOneCanonicalSegment_ShouldReject(string? name)
    {
        var error = Assert.Throws<ArgumentException>(() => KnowledgeDocumentPathPolicy.NormalizeUploadedFileName(name));
        Assert.Equal("fileName", error.ParamName);
    }

    [Theory]
    [InlineData("CON.md")]
    [InlineData("doc:1.md")]
    [InlineData("my report")]
    [InlineData("\u77e5\u8bc6.md")]
    public void NormalizeUploadedFileName_WhenValid_ShouldPreserveName(string name)
        => Assert.Equal(name, KnowledgeDocumentPathPolicy.NormalizeUploadedFileName(name));

    [Theory]
    [InlineData("report", "", "report", "")]
    [InlineData("guides/Intro.MD", "guides", "Intro.MD", ".MD")]
    [InlineData("folder.v1/nested/report", "folder.v1/nested", "report", "")]
    [InlineData("doc:1.md", "", "doc:1.md", ".md")]
    [InlineData("folder/.name", "folder", ".name", ".name")]
    [InlineData("folder/name.", "folder", "name.", "")]
    public void PathHelpers_WhenGivenLogicalPath_ShouldUseSlashSegments(
        string path, string directory, string name, string extension)
    {
        Assert.Equal(directory, KnowledgeDocumentPathPolicy.GetDirectoryPath(path));
        Assert.Equal(name, KnowledgeDocumentPathPolicy.GetFileName(path));
        Assert.Equal(extension, KnowledgeDocumentPathPolicy.GetExtension(path));
    }
}
