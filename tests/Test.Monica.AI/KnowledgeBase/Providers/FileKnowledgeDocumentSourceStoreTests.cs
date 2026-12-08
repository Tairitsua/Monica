using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Monica.AI.KnowledgeBase.Providers;
using Monica.Modules;

namespace Test.Monica.AI.KnowledgeBase.Providers;

public sealed class FileKnowledgeDocumentSourceStoreTests : IDisposable
{
    private const string KNOWLEDGE_BASE_ID = "con";
    private const string CONTENT = "# Recorded\n\nUploaded source content.";
    private readonly string _owned = Directory.CreateTempSubdirectory("monica-kb-source-").FullName;
    private readonly string _root;
    private readonly FileKnowledgeDocumentSourceStore _store;

    public FileKnowledgeDocumentSourceStoreTests()
    {
        _root = Path.Combine(_owned, "document_sources");
        _store = new FileKnowledgeDocumentSourceStore(Options.Create(new ModuleKnowledgeBaseOption
        {
            UploadedDocumentSourceRootPath = _root
        }));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("guides/../note.md")]
    [InlineData("guides/./note.md")]
    [InlineData("guides//note.md")]
    [InlineData("guides /note.md")]
    [InlineData("guides/ note.md")]
    [InlineData("guides\\note.md")]
    [InlineData("/note.md")]
    [InlineData("note.md/")]
    [InlineData("C:note.md")]
    [InlineData(" note.md")]
    [InlineData("note.md\t")]
    [InlineData("a\0b.md")]
    public async Task SourceOperations_WhenDocumentPathIsInvalid_ShouldRejectWithoutChangingFiles(string documentPath)
    {
        var marker = Path.Combine(_owned, "marker.txt");
        File.WriteAllText(marker, CONTENT);
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<ArgumentException>(() => _store.SaveContentAsync(KNOWLEDGE_BASE_ID, documentPath, CONTENT, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.GetContentAsync(KNOWLEDGE_BASE_ID, documentPath, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.DeleteContentAsync(KNOWLEDGE_BASE_ID, documentPath, ct));

        Directory.Exists(_root).Should().BeFalse();
        Directory.GetFiles(_owned, "*", SearchOption.AllDirectories).Should().Equal(marker);
        File.ReadAllText(marker).Should().Be(CONTENT);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("two words")]
    public async Task SourceOperations_WhenKnowledgeBaseIdIsInvalid_ShouldRejectWithoutChangingFiles(string knowledgeBaseId)
    {
        var marker = Path.Combine(_owned, "marker.txt");
        File.WriteAllText(marker, CONTENT);
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<ArgumentException>(() => _store.SaveContentAsync(knowledgeBaseId, "note.md", CONTENT, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.GetContentAsync(knowledgeBaseId, "note.md", ct));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.DeleteContentAsync(knowledgeBaseId, "note.md", ct));
        await Assert.ThrowsAsync<ArgumentException>(() => _store.DeleteKnowledgeBaseAsync(knowledgeBaseId, ct));

        Directory.Exists(_root).Should().BeFalse();
        Directory.GetFiles(_owned, "*", SearchOption.AllDirectories).Should().Equal(marker);
        File.ReadAllText(marker).Should().Be(CONTENT);
    }

    [Fact]
    public async Task SaveContentAsync_WhenDocumentPathHasUnpairedSurrogate_ShouldRejectWithoutWriting()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _store.SaveContentAsync(KNOWLEDGE_BASE_ID, "\ud800.md", CONTENT, TestContext.Current.CancellationToken));

        Directory.Exists(_root).Should().BeFalse();
    }

    [Fact]
    public async Task SaveContentAsync_WhenLogicalNamesSharePhysicalFileSystemConstraints_ShouldKeepDistinctV2Files()
    {
        var ct = TestContext.Current.CancellationToken;
        var longSegment = new string('\u77e5', 300);
        string[] paths =
        [
            "report", "report.txt", "doc:1.md", "doc_1.md", "guides", "guides/intro.md", "CON.md",
            "\u017f.md", "S.md", "Case.MD", "case.md",
            "\u77e5\u8bc6 \u5e93#1(\u7ec8\u7a3f).md", $"{longSegment}/{longSegment}/a.md", $"{longSegment}/{longSegment}/b.md"
        ];

        foreach (var path in paths)
        {
            await _store.SaveContentAsync(" CON ", path, $"{CONTENT}\n{path}", ct);
        }

        foreach (var path in paths)
        {
            var expected = $"{CONTENT}\n{path}";
            (await _store.GetContentAsync(KNOWLEDGE_BASE_ID, path, ct)).Should().Be(expected);
            var physicalPath = GetExpectedPath(KNOWLEDGE_BASE_ID, path);
            File.ReadAllBytes(physicalPath).Should().Equal(Encoding.UTF8.GetBytes(expected));
        }

        Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Should()
            .BeEquivalentTo(paths.Select(path => GetExpectedPath(KNOWLEDGE_BASE_ID, path)));
    }

    [Fact]
    public async Task SaveContentAsync_WhenReplacingExistingContent_ShouldPublishNewTextWithoutTemporaryFiles()
    {
        var ct = TestContext.Current.CancellationToken;
        await _store.SaveContentAsync(KNOWLEDGE_BASE_ID, "note.md", CONTENT, ct);
        const string replacement = "\ufeffRevised\u77e5\u8bc6";

        await _store.SaveContentAsync(KNOWLEDGE_BASE_ID, "note.md", replacement, ct);

        (await _store.GetContentAsync(KNOWLEDGE_BASE_ID, "note.md", ct)).Should().Be(replacement);
        Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Should().Equal(GetExpectedPath(KNOWLEDGE_BASE_ID, "note.md"));
    }

    [Fact]
    public async Task SaveContentAsync_WhenSourceReadIsInFlight_ShouldReplaceAfterTheReadCompletes()
    {
        var ct = TestContext.Current.CancellationToken;
        var original = new string('a', 2 * 1024 * 1024);
        await _store.SaveContentAsync(KNOWLEDGE_BASE_ID, "note.md", original, ct);

        var read = _store.GetContentAsync(KNOWLEDGE_BASE_ID, "note.md", ct);
        var write = _store.SaveContentAsync(KNOWLEDGE_BASE_ID, "note.md", CONTENT, ct);
        await Task.WhenAll(read, write);

        Assert.Equal(original, await read);
        (await _store.GetContentAsync(KNOWLEDGE_BASE_ID, "note.md", ct)).Should().Be(CONTENT);
        Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Should().Equal(GetExpectedPath(KNOWLEDGE_BASE_ID, "note.md"));
    }

    [Fact]
    public async Task SaveContentAsync_WhenCancelled_ShouldPreserveExistingContent()
    {
        var ct = TestContext.Current.CancellationToken;
        await _store.SaveContentAsync(KNOWLEDGE_BASE_ID, "note.md", CONTENT, ct);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _store.SaveContentAsync(KNOWLEDGE_BASE_ID, "note.md", "Replacement", cancellation.Token));

        (await _store.GetContentAsync(KNOWLEDGE_BASE_ID, "note.md", ct)).Should().Be(CONTENT);
        Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Should().Equal(GetExpectedPath(KNOWLEDGE_BASE_ID, "note.md"));
    }

    [Fact]
    public async Task SaveContentAsync_WhenPublicationFails_ShouldRemoveTemporaryFile()
    {
        var destination = GetExpectedPath(KNOWLEDGE_BASE_ID, "note.md");
        Directory.CreateDirectory(destination);

        var failure = await Record.ExceptionAsync(() =>
            _store.SaveContentAsync(KNOWLEDGE_BASE_ID, "note.md", CONTENT, TestContext.Current.CancellationToken));

        (failure is IOException or UnauthorizedAccessException).Should().BeTrue();
        Directory.Exists(destination).Should().BeTrue();
        Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteOperations_WhenRepeated_ShouldBeIdempotentAndRetainOtherIdentities()
    {
        var ct = TestContext.Current.CancellationToken;
        (await _store.GetContentAsync(KNOWLEDGE_BASE_ID, "absent.md", ct)).Should().BeNull();
        await _store.DeleteContentAsync(KNOWLEDGE_BASE_ID, "absent.md", ct);
        await _store.DeleteKnowledgeBaseAsync(KNOWLEDGE_BASE_ID, ct);
        await _store.SaveContentAsync(KNOWLEDGE_BASE_ID, "report", CONTENT, ct);
        await _store.SaveContentAsync(KNOWLEDGE_BASE_ID, "report.txt", "Another document", ct);
        await _store.SaveContentAsync("second", "report", CONTENT, ct);

        await _store.DeleteContentAsync(KNOWLEDGE_BASE_ID, "report", ct);
        await _store.DeleteContentAsync(KNOWLEDGE_BASE_ID, "report", ct);
        (await _store.GetContentAsync(KNOWLEDGE_BASE_ID, "report", ct)).Should().BeNull();
        (await _store.GetContentAsync(KNOWLEDGE_BASE_ID, "report.txt", ct)).Should().Be("Another document");

        await _store.DeleteKnowledgeBaseAsync(" CON ", ct);
        await _store.DeleteKnowledgeBaseAsync(KNOWLEDGE_BASE_ID, ct);
        Directory.Exists(Path.Combine(_root, "_v2", $"kb-{KNOWLEDGE_BASE_ID}")).Should().BeFalse();
        (await _store.GetContentAsync("second", "report", ct)).Should().Be(CONTENT);
    }

    private string GetExpectedPath(string kbId, string path)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path))).ToLowerInvariant();
        return Path.Combine(_root, "_v2", $"kb-{kbId}", $"{hash}.txt");
    }

    public void Dispose() => Directory.Delete(_owned, recursive: true);
}
