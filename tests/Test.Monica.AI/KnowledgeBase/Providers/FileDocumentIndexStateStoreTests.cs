using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.AI.KnowledgeBase.Abstractions;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.KnowledgeBase.Providers;
using Monica.Modules;
using NSubstitute;

namespace Test.Monica.AI.KnowledgeBase.Providers;

public sealed class FileDocumentIndexStateStoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("monica-kb-inventory-").FullName;
    private readonly string _filePath;
    private readonly FileDocumentIndexStateStore _store;

    public FileDocumentIndexStateStoreTests()
    {
        _filePath = Path.Combine(_root, "state.json");
        _store = new FileDocumentIndexStateStore(Options.Create(new ModuleKnowledgeBaseOption
        {
            DocumentIndexStateStoreFilePath = _filePath
        }), NullLogger<FileDocumentIndexStateStore>.Instance);
    }

    [Fact]
    public async Task AddPendingDocumentStatesAsync_WhenDuplicatesExist_ShouldPreserveCanonicalRowsAndAddTheRest()
    {
        var ct = TestContext.Current.CancellationToken;
        var original = State("Guide.md");
        original.Status = DocumentStatus.Done;
        original.ChunkCount = 3;
        await _store.UpsertDocumentStateAsync(original, ct);

        var result = await _store.AddPendingDocumentStatesAsync("kb",
            [State("guide.md"), State("New.md"), State("NEW.MD"), State("\u017f.md"), State("S.md")], ct);

        result.Should().Be(new KnowledgeBaseDocumentImportResult(3, 2));
        var states = await _store.GetDocumentStatesAsync("kb", ct);
        states.Select(state => state.DocumentPath).Should().BeEquivalentTo(["Guide.md", "New.md", "\u017f.md", "S.md"]);
        var retained = (await _store.GetDocumentStateAsync("KB", "GUIDE.MD", ct))!;
        retained.DocumentPath.Should().Be("Guide.md");
        retained.Status.Should().Be(DocumentStatus.Done);
        retained.ChunkCount.Should().Be(3);
        retained.RowVersion.Should().Be(1);
        states.Where(state => state.DocumentPath != original.DocumentPath).Should()
            .OnlyContain(state => state.Status == DocumentStatus.Pending && state.RowVersion == 1);
        Directory.GetFiles(_root).Should().Equal(_filePath);
    }

    [Fact]
    public async Task AddPendingDocumentStatesAsync_WhenBatchesOverlap_ShouldAcceptSharedDocumentOnlyOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = _store.AddPendingDocumentStatesAsync("kb", [State("shared.md"), State("first.md")], ct);
        var second = _store.AddPendingDocumentStatesAsync("kb", [State("SHARED.MD"), State("second.md")], ct);

        var results = await Task.WhenAll(first, second);

        results.Sum(result => result.AddedCount).Should().Be(3);
        results.Sum(result => result.SkippedCount).Should().Be(1);
        var states = await _store.GetDocumentStatesAsync("kb", ct);
        states.Should().HaveCount(3);
        var shared = states.Should().ContainSingle(state =>
            string.Equals(state.DocumentPath, "shared.md", StringComparison.OrdinalIgnoreCase)).Which;
        shared.DocumentPath.Should().Be(results[0].AddedCount == 2 ? "shared.md" : "SHARED.MD");
        Directory.GetFiles(_root).Should().Equal(_filePath);
    }

    [Fact]
    public async Task AddPendingDocumentStatesAsync_WhenEnumerationFails_ShouldNotPublishPartialBatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await _store.AddPendingDocumentStatesAsync("kb", [State("existing.md")], ct);
        var before = File.ReadAllBytes(_filePath);
        static IEnumerable<DocumentIndexState> InterruptedBatch()
        {
            yield return State("first.md");
            throw new IOException("Import enumeration failed.");
        }

        await Assert.ThrowsAsync<IOException>(() => _store.AddPendingDocumentStatesAsync("kb", InterruptedBatch(), ct));

        File.ReadAllBytes(_filePath).Should().Equal(before);
        (await _store.GetDocumentStatesAsync("kb", ct)).Should().ContainSingle().Which.DocumentPath.Should().Be("existing.md");
        Directory.GetFiles(_root).Should().Equal(_filePath);
    }

    [Fact]
    public async Task AddPendingDocumentStatesAsync_WhenExistingStateIsUnreadable_ShouldNotReplaceIt()
    {
        const string original = "{";
        File.WriteAllText(_filePath, original);

        await Assert.ThrowsAnyAsync<JsonException>(() =>
            _store.AddPendingDocumentStatesAsync("kb", [State("new.md")], TestContext.Current.CancellationToken));

        File.ReadAllText(_filePath).Should().Be(original);
        Directory.GetFiles(_root).Should().Equal(_filePath);
    }

    [Fact]
    public async Task UpdateDocumentStateIfExistsAsync_WhenRowWasDeletedAfterReading_ShouldNotRecreateIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await _store.UpsertDocumentStateAsync(State("Deleted.md"), ct);
        var stale = (await _store.GetDocumentStateAsync("kb", "deleted.md", ct))!;
        await _store.DeleteDocumentStateAsync("kb", "DELETED.MD", ct);
        stale.Status = DocumentStatus.Error;

        await _store.UpdateDocumentStateIfExistsAsync(stale, ct);

        (await _store.GetDocumentStateAsync("kb", "deleted.md", ct)).Should().BeNull();
    }

    [Fact]
    public async Task GetDocumentAsync_WhenLookingUpSingleDocument_ShouldUseStateLookupAndReturnStoredIdentity()
    {
        var ct = TestContext.Current.CancellationToken;
        var states = Substitute.For<IDocumentIndexStateStore>();
        states.GetDocumentStateAsync("kb", "GUIDE.MD", ct).Returns(State("Guide.md"));
        var inventory = new DocumentIndexStateKnowledgeBaseStore(states);

        var document = await inventory.GetDocumentAsync("kb", "GUIDE.MD", ct);

        document.Should().NotBeNull();
        document!.Id.Should().Be("Guide.md");
        document.KnowledgeBaseId.Should().Be("kb");
        await states.Received(1).GetDocumentStateAsync("kb", "GUIDE.MD", ct);
        await states.DidNotReceive().GetDocumentStatesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    private static DocumentIndexState State(string path) => new()
    {
        KnowledgeBaseId = "kb", DocumentPath = path, DocumentName = path, SourceKind = KnowledgeDocumentSourceKinds.Uploaded
    };

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
