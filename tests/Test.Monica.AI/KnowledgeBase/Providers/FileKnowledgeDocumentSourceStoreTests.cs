using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Monica.AI.KnowledgeBase.Providers;
using Monica.Modules;

namespace Test.Monica.AI.KnowledgeBase.Providers;

public sealed class FileKnowledgeDocumentSourceStoreTests : IDisposable
{
    private const string KNOWLEDGE_BASE_ID = "kb";
    private const string CONTENT = "# Recorded\n\nUploaded source content.";
    private const string OUTSIDE_CONTENT = "# Outside\n\nThis file belongs to a directory outside the knowledge base.";

    // The two intermediate levels keep a two-segment climb inside the owned directory, where assertions observe it.
    private readonly string _owned = Path.Combine(
        Path.GetTempPath(), "Test.Monica.AI", "knowledge-sources", Guid.NewGuid().ToString("N"));

    private readonly string _root;
    private readonly FileKnowledgeDocumentSourceStore _store;

    public FileKnowledgeDocumentSourceStoreTests()
    {
        _root = Path.Combine(_owned, "a", "b", "document_sources");
        _store = new FileKnowledgeDocumentSourceStore(Options.Create(new ModuleKnowledgeBaseOption
        {
            UploadedDocumentSourceRootPath = _root
        }));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".. ")]
    [InlineData("..\\")]
    [InlineData(".. /note.md")]
    [InlineData("..\\note.md")]
    [InlineData(".. /.. /note.md")]
    [InlineData("..\\../note.md")]
    [InlineData("/note.md")]
    [InlineData("C:\\note.md")]
    public async Task SaveContentAsync_WhenDocumentPathClimbsOut_ShouldKeepEveryFileInsideTheKnowledgeBaseDirectory(
        string documentPath)
    {
        var sentinels = PlaceOutsideSentinels();

        await SaveIgnoringRejectionAsync(documentPath);

        ListOwnedFiles().Should().OnlyContain(path => IsInsideKnowledgeBase(path) || sentinels.Contains(path));
        sentinels.Should().OnlyContain(path => File.ReadAllText(path) == OUTSIDE_CONTENT);
    }

    [Theory]
    [InlineData(".. /sentinel.md")]
    [InlineData("..\\sentinel.md")]
    [InlineData(".. /.. /sentinel.md")]
    public async Task GetContentAsync_WhenDocumentPathClimbsOut_ShouldNotReturnOutsideContent(string documentPath)
    {
        PlaceOutsideSentinels();

        string? content = null;
        try
        {
            content = await _store.GetContentAsync(KNOWLEDGE_BASE_ID, documentPath, TestContext.Current.CancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            // Rejecting the path is an acceptable outcome; reading outside the directory is not.
        }

        (content == OUTSIDE_CONTENT).Should().BeFalse();
    }

    [Theory]
    [InlineData(".. /sentinel.md")]
    [InlineData("..\\sentinel.md")]
    [InlineData(".. /.. /sentinel.md")]
    public async Task DeleteContentAsync_WhenDocumentPathClimbsOut_ShouldKeepOutsideFiles(string documentPath)
    {
        var sentinels = PlaceOutsideSentinels();

        try
        {
            await _store.DeleteContentAsync(KNOWLEDGE_BASE_ID, documentPath, TestContext.Current.CancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            // Rejecting the path is an acceptable outcome; deleting outside the directory is not.
        }

        sentinels.Should().OnlyContain(path => File.Exists(path));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".. ")]
    [InlineData(".")]
    [InlineData(" . ")]
    public async Task SaveContentAsync_WhenKnowledgeBaseIdDoesNotOwnASubdirectory_ShouldRejectWithoutWritingFiles(
        string knowledgeBaseId)
    {
        var act = () => _store.SaveContentAsync(knowledgeBaseId, "note.md", CONTENT, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(act);
        ListOwnedFiles().Should().BeEmpty();
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    public async Task DeleteKnowledgeBaseAsync_WhenKnowledgeBaseIdDoesNotOwnASubdirectory_ShouldRejectAndKeepOtherDirectories(
        string knowledgeBaseId)
    {
        var guards = new[]
        {
            PlaceOutsideFile(Path.Combine(_owned, "a", "b", "guard.md")),
            PlaceOutsideFile(Path.Combine(_root, "other", "note.md"))
        };

        var act = () => _store.DeleteKnowledgeBaseAsync(knowledgeBaseId, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(act);
        guards.Should().OnlyContain(path => File.Exists(path));
    }

    [Fact]
    public async Task SaveContentAsync_WhenFileNameUsesCjkSpacesAndSymbols_ShouldRoundTripInsideTheKnowledgeBaseDirectory()
    {
        const string fileName = "知识 库#1(终稿).md";
        var expected = Path.Combine(_root, KNOWLEDGE_BASE_ID, fileName);

        await _store.SaveContentAsync(KNOWLEDGE_BASE_ID, $"  {fileName}  ", CONTENT, TestContext.Current.CancellationToken);

        File.Exists(expected).Should().BeTrue();
        (await _store.GetContentAsync(KNOWLEDGE_BASE_ID, fileName, TestContext.Current.CancellationToken))
            .Should().Be(CONTENT);

        await _store.DeleteContentAsync(KNOWLEDGE_BASE_ID, fileName, TestContext.Current.CancellationToken);
        File.Exists(expected).Should().BeFalse();
    }

    [Theory]
    [InlineData("guides/start/overview.md")]
    [InlineData("guides\\start\\overview.md")]
    public async Task SaveContentAsync_WhenDocumentPathHasSubdirectories_ShouldKeepRelativeLayout(string documentPath)
    {
        await _store.SaveContentAsync(KNOWLEDGE_BASE_ID, documentPath, CONTENT, TestContext.Current.CancellationToken);

        File.Exists(Path.Combine(_root, KNOWLEDGE_BASE_ID, "guides", "start", "overview.md")).Should().BeTrue();
        (await _store.GetContentAsync(KNOWLEDGE_BASE_ID, documentPath, TestContext.Current.CancellationToken))
            .Should().Be(CONTENT);
    }

    [Theory]
    [InlineData("a/../note.md")]
    [InlineData("a/.. /note.md")]
    [InlineData("a/./note.md")]
    [InlineData("a//note.md")]
    public async Task SaveContentAsync_WhenDocumentPathContainsDotSegments_ShouldDropThem(string documentPath)
    {
        await _store.SaveContentAsync(KNOWLEDGE_BASE_ID, documentPath, CONTENT, TestContext.Current.CancellationToken);

        ListOwnedFiles().Should().ContainSingle()
            .Which.Should().Be(Path.GetFullPath(Path.Combine(_root, KNOWLEDGE_BASE_ID, "a", "note.md")));
    }

    [Fact]
    public async Task SaveContentAsync_WhenFileNameHasNoExtension_ShouldAppendTxtExtension()
    {
        await _store.SaveContentAsync(KNOWLEDGE_BASE_ID, "report", CONTENT, TestContext.Current.CancellationToken);

        File.Exists(Path.Combine(_root, KNOWLEDGE_BASE_ID, "report.txt")).Should().BeTrue();
        (await _store.GetContentAsync(KNOWLEDGE_BASE_ID, "report", TestContext.Current.CancellationToken))
            .Should().Be(CONTENT);
    }

    [Fact]
    public async Task DeleteKnowledgeBaseAsync_WhenKnowledgeBaseDirectoryExists_ShouldRemoveOnlyThatDirectory()
    {
        await _store.SaveContentAsync("first", "note.md", CONTENT, TestContext.Current.CancellationToken);
        await _store.SaveContentAsync("second", "note.md", CONTENT, TestContext.Current.CancellationToken);

        await _store.DeleteKnowledgeBaseAsync("first", TestContext.Current.CancellationToken);

        Directory.Exists(Path.Combine(_root, "first")).Should().BeFalse();
        Directory.Exists(Path.Combine(_root, "second")).Should().BeTrue();
    }

    private string[] PlaceOutsideSentinels()
    =>
    [
        PlaceOutsideFile(Path.Combine(_root, "sentinel.md")),
        PlaceOutsideFile(Path.Combine(_owned, "a", "b", "sentinel.md"))
    ];

    private static string PlaceOutsideFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, OUTSIDE_CONTENT);
        return Path.GetFullPath(path);
    }

    private async Task SaveIgnoringRejectionAsync(string documentPath)
    {
        try
        {
            await _store.SaveContentAsync(KNOWLEDGE_BASE_ID, documentPath, CONTENT, TestContext.Current.CancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            // Rejecting the path is an acceptable outcome; writing outside the directory is not.
        }
    }

    private bool IsInsideKnowledgeBase(string fullPath)
        => fullPath.StartsWith(
            Path.Combine(_root, KNOWLEDGE_BASE_ID) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private List<string> ListOwnedFiles()
        => Directory.Exists(_owned)
            ? Directory.EnumerateFiles(_owned, "*", SearchOption.AllDirectories)
                .Select(Path.GetFullPath)
                .ToList()
            : [];

    public void Dispose()
    {
        var parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Test.Monica.AI", "knowledge-sources"));
        var target = Path.GetFullPath(_owned);
        var relative = Path.GetRelativePath(parent, target);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) || relative == ".")
            throw new InvalidOperationException("The test directory escaped its owned temporary root.");
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
    }
}
