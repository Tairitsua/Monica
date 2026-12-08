using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.AI.KnowledgeBase.Abstractions;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.KnowledgeBase.Services;
using Monica.Markdown.Abstractions;
using Monica.Markdown.Models;
using NSubstitute;
using KnowledgeBaseModel = Monica.AI.KnowledgeBase.Models.KnowledgeBase;

namespace Test.Monica.AI.KnowledgeBase.Services;

public sealed class KnowledgeDocumentServiceTests
{
    private const string KNOWLEDGE_BASE_ID = "kb";
    private const string FILE_NAME = "Note.md";
    private const string CONTENT = "# Recorded\n\nUploaded source content.";
    private readonly IKnowledgeBaseStore _inventory = Substitute.For<IKnowledgeBaseStore>();
    private readonly IKnowledgeDocumentSourceStore _sources = Substitute.For<IKnowledgeDocumentSourceStore>();
    private readonly IMarkdownDocumentCatalog _catalog = Substitute.For<IMarkdownDocumentCatalog>();
    private readonly IKnowledgeBaseLifecycleHandler _lifecycle = Substitute.For<IKnowledgeBaseLifecycleHandler>();
    private readonly KnowledgeDocumentService _service;

    public KnowledgeDocumentServiceTests()
    {
        _inventory.GetKnowledgeBaseAsync(KNOWLEDGE_BASE_ID, Arg.Any<CancellationToken>()).Returns(new KnowledgeBaseModel
        {
            Id = KNOWLEDGE_BASE_ID, Name = "Knowledge base"
        });
        _inventory.GetDocumentAsync(KNOWLEDGE_BASE_ID, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((DocumentQueueItem?)null);
        _inventory.GetDocumentInventoryAsync(KNOWLEDGE_BASE_ID, Arg.Any<CancellationToken>())
            .Returns(Array.Empty<DocumentQueueItem>());
        _inventory.AddPendingDocumentsAsync(
                KNOWLEDGE_BASE_ID, Arg.Any<IEnumerable<DocumentIndexState>>(), Arg.Any<CancellationToken>())
            .Returns(new KnowledgeBaseDocumentImportResult(AddedCount: 1, SkippedCount: 0));
        _service = new KnowledgeDocumentService(_inventory, _sources, _catalog, [_lifecycle]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("folder/note.md")]
    [InlineData("folder\\note.md")]
    [InlineData("/note.md")]
    [InlineData("C:note.md")]
    [InlineData(" note.md")]
    [InlineData("note.md ")]
    [InlineData("\tnote.md")]
    [InlineData("note.md\n")]
    [InlineData("no\0te.md")]
    public async Task UploadAsync_WhenFileNameIsInvalid_ShouldRejectBeforeAnySideEffects(string? fileName)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.UploadAsync(KNOWLEDGE_BASE_ID, fileName!, CONTENT, TestContext.Current.CancellationToken));

        _inventory.ReceivedCalls().Should().BeEmpty();
        _sources.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData("bad id", FILE_NAME, CONTENT)]
    [InlineData(KNOWLEDGE_BASE_ID, FILE_NAME, null)]
    [InlineData(KNOWLEDGE_BASE_ID, FILE_NAME, "")]
    public async Task UploadAsync_WhenIdentityOrContentIsInvalid_ShouldRejectBeforeAnySideEffects(
        string kbId, string fileName, string? content)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.UploadAsync(kbId, fileName, content!,
            TestContext.Current.CancellationToken));

        _inventory.ReceivedCalls().Should().BeEmpty();
        _sources.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task UploadAsync_WhenFileNameIsValid_ShouldPublishSourceBeforeInventory()
    {
        var ct = TestContext.Current.CancellationToken;
        const string fileName = "\u77e5\u8bc6 \u5e93#1(\u7ec8\u7a3f).md";

        await _service.UploadAsync(" KB ", fileName, CONTENT, ct);

        Received.InOrder(() =>
        {
            _ = _inventory.GetDocumentAsync(KNOWLEDGE_BASE_ID, fileName, ct);
            _ = _sources.SaveContentAsync(KNOWLEDGE_BASE_ID, fileName, CONTENT, ct);
            _ = _inventory.AddPendingDocumentsAsync(KNOWLEDGE_BASE_ID,
                Arg.Is<IEnumerable<DocumentIndexState>>(documents => documents.Single().DocumentPath == fileName
                    && documents.Single().KnowledgeBaseId == KNOWLEDGE_BASE_ID
                    && documents.Single().SourceKind == KnowledgeDocumentSourceKinds.Uploaded), ct);
            _ = _inventory.UpsertKnowledgeBaseAsync(Arg.Any<KnowledgeBaseModel>(), ct);
        });
    }

    [Fact]
    public async Task UploadAsync_WhenDocumentAlreadyExists_ShouldNotOverwriteSource()
    {
        var ct = TestContext.Current.CancellationToken;
        _inventory.GetDocumentAsync(KNOWLEDGE_BASE_ID, "note.md", ct).Returns(Document(FILE_NAME));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.UploadAsync("KB", "note.md", "Replacement", ct));

        _sources.ReceivedCalls().Should().BeEmpty();
        await _inventory.DidNotReceive().AddPendingDocumentsAsync(
            Arg.Any<string>(), Arg.Any<IEnumerable<DocumentIndexState>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UploadAsync_WhenSourceSaveFails_ShouldNotRecordInventory()
    {
        var ct = TestContext.Current.CancellationToken;
        var failure = new IOException("Source write failed.");
        _sources.SaveContentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, CONTENT, ct).Returns(Task.FromException(failure));

        (await Assert.ThrowsAsync<IOException>(() => _service.UploadAsync(KNOWLEDGE_BASE_ID, FILE_NAME, CONTENT, ct)))
            .Should().BeSameAs(failure);

        await _inventory.DidNotReceive().AddPendingDocumentsAsync(
            Arg.Any<string>(), Arg.Any<IEnumerable<DocumentIndexState>>(), Arg.Any<CancellationToken>());
        await _inventory.DidNotReceive().UpsertKnowledgeBaseAsync(Arg.Any<KnowledgeBaseModel>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UploadAsync_WhenInventoryPublicationFails_ShouldRemoveNewSourceEvenIfCancelled(bool cancelled)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var ct = cancellation.Token;
        string? savedContent = null;
        _sources.SaveContentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, CONTENT, ct).Returns(_ =>
        {
            savedContent = CONTENT;
            return Task.CompletedTask;
        });
        _sources.DeleteContentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, CancellationToken.None).Returns(_ =>
        {
            savedContent = null;
            return Task.CompletedTask;
        });
        Exception failure = cancelled ? new OperationCanceledException(ct) : new IOException("Inventory write failed.");
        _inventory.AddPendingDocumentsAsync(KNOWLEDGE_BASE_ID, Arg.Any<IEnumerable<DocumentIndexState>>(), ct).Returns(_ =>
        {
            savedContent.Should().Be(CONTENT);
            if (cancelled)
            {
                cancellation.Cancel();
            }
            return Task.FromException<KnowledgeBaseDocumentImportResult>(failure);
        });

        var observed = await Record.ExceptionAsync(() => _service.UploadAsync(KNOWLEDGE_BASE_ID, FILE_NAME, CONTENT, ct));

        observed.Should().BeSameAs(failure);
        savedContent.Should().BeNull();
        await _sources.Received(1).DeleteContentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, CancellationToken.None);
        await _inventory.DidNotReceive().UpsertKnowledgeBaseAsync(Arg.Any<KnowledgeBaseModel>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UploadAsync_WhenCleanupAlsoFails_ShouldPreserveInventoryFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        var failure = new IOException("Inventory write failed.");
        _inventory.AddPendingDocumentsAsync(KNOWLEDGE_BASE_ID, Arg.Any<IEnumerable<DocumentIndexState>>(), ct)
            .Returns(Task.FromException<KnowledgeBaseDocumentImportResult>(failure));
        _sources.DeleteContentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, CancellationToken.None)
            .Returns(Task.FromException(new UnauthorizedAccessException("Cleanup failed.")));

        (await Assert.ThrowsAsync<IOException>(() => _service.UploadAsync(KNOWLEDGE_BASE_ID, FILE_NAME, CONTENT, ct)))
            .Should().BeSameAs(failure);
    }

    [Fact]
    public async Task UploadAsync_WhenInventoryReportsDuplicate_ShouldNotDeletePublishedSource()
    {
        var ct = TestContext.Current.CancellationToken;
        _inventory.AddPendingDocumentsAsync(KNOWLEDGE_BASE_ID, Arg.Any<IEnumerable<DocumentIndexState>>(), ct)
            .Returns(new KnowledgeBaseDocumentImportResult(0, 1));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.UploadAsync(KNOWLEDGE_BASE_ID, FILE_NAME, CONTENT, ct));

        await _sources.Received(1).SaveContentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, CONTENT, ct);
        await _sources.DidNotReceive().DeleteContentAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ImportMarkdownAsync_WhenAnyRequestedPathIsInvalid_ShouldRejectWholeImport()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.ImportMarkdownAsync(KNOWLEDGE_BASE_ID, "group", ["valid.md", " invalid.md"], TestContext.Current.CancellationToken));

        _catalog.ReceivedCalls().Should().BeEmpty();
        _inventory.ReceivedCalls().Should().BeEmpty();
        _sources.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task ImportMarkdownAsync_WhenCatalogPathIsInvalid_ShouldRejectWholeImport()
    {
        var ct = TestContext.Current.CancellationToken;
        _catalog.GetDocumentsAsync("group").Returns(new List<MarkdownDocument> { Markdown("valid.md"), Markdown("folder//note.md") });

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.ImportMarkdownAsync(KNOWLEDGE_BASE_ID, "group", ["valid.md"], ct));

        await _inventory.DidNotReceive().AddPendingDocumentsAsync(
            Arg.Any<string>(), Arg.Any<IEnumerable<DocumentIndexState>>(), Arg.Any<CancellationToken>());
        await _inventory.DidNotReceive().UpsertKnowledgeBaseAsync(Arg.Any<KnowledgeBaseModel>(), Arg.Any<CancellationToken>());
        _sources.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task GetPreviewAsync_WhenDocumentLookupUsesAlias_ShouldReadCanonicalSourceWithoutLoadingInventory()
    {
        var ct = TestContext.Current.CancellationToken;
        _inventory.GetDocumentAsync(KNOWLEDGE_BASE_ID, "NOTE.MD", ct).Returns(Document(FILE_NAME));
        _sources.GetContentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, ct).Returns(CONTENT);

        var preview = await _service.GetPreviewAsync(" KB ", "NOTE.MD", ct);

        preview.Should().NotBeNull();
        preview!.KnowledgeBaseId.Should().Be(KNOWLEDGE_BASE_ID);
        preview.DocumentId.Should().Be(FILE_NAME);
        preview.Content.Should().Be(CONTENT);
        await _sources.Received(1).GetContentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, ct);
        await _inventory.DidNotReceive().GetDocumentInventoryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemoveAsync_WhenDocumentExists_ShouldRemoveVectorsThenSourceThenInventory()
    {
        var ct = TestContext.Current.CancellationToken;
        _inventory.GetDocumentAsync(KNOWLEDGE_BASE_ID, "NOTE.MD", ct).Returns(Document(FILE_NAME));

        await _service.RemoveAsync(" KB ", "NOTE.MD", ct);

        Received.InOrder(() =>
        {
            _ = _lifecycle.OnDocumentRemovingAsync(KNOWLEDGE_BASE_ID, FILE_NAME, ct);
            _ = _sources.DeleteContentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, ct);
            _ = _inventory.DeleteDocumentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, ct);
            _ = _inventory.UpsertKnowledgeBaseAsync(Arg.Any<KnowledgeBaseModel>(), ct);
        });
    }

    [Fact]
    public async Task RemoveAsync_WhenDocumentIsMissing_ShouldNotTouchDownstreamResources()
    {
        var ct = TestContext.Current.CancellationToken;

        await _service.RemoveAsync(KNOWLEDGE_BASE_ID, FILE_NAME, ct);

        _lifecycle.ReceivedCalls().Should().BeEmpty();
        _sources.ReceivedCalls().Should().BeEmpty();
        await _inventory.DidNotReceive().DeleteDocumentAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _inventory.DidNotReceive().UpsertKnowledgeBaseAsync(Arg.Any<KnowledgeBaseModel>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoveAsync_WhenFeatureOrSourceRemovalFails_ShouldKeepInventory(bool vectorFailure)
    {
        var ct = TestContext.Current.CancellationToken;
        _inventory.GetDocumentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, ct).Returns(Document(FILE_NAME));
        if (vectorFailure)
        {
            _lifecycle.OnDocumentRemovingAsync(KNOWLEDGE_BASE_ID, FILE_NAME, ct)
                .Returns(Task.FromException(new IOException("Vector removal failed.")));
        }
        else
        {
            _sources.DeleteContentAsync(KNOWLEDGE_BASE_ID, FILE_NAME, ct)
                .Returns(Task.FromException(new IOException("Source removal failed.")));
        }

        await Assert.ThrowsAsync<IOException>(() => _service.RemoveAsync(KNOWLEDGE_BASE_ID, FILE_NAME, ct));

        await _inventory.DidNotReceive().DeleteDocumentAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        if (vectorFailure)
        {
            _sources.ReceivedCalls().Should().BeEmpty();
        }
    }

    [Fact]
    public async Task ClearAsync_WhenDocumentsExist_ShouldRemoveVectorsThenSourcesThenInventory()
    {
        var ct = TestContext.Current.CancellationToken;
        _inventory.DeleteDocumentsAsync(KNOWLEDGE_BASE_ID, ct).Returns(2);

        (await _service.ClearAsync(" KB ", ct)).Should().Be(2);

        Received.InOrder(() =>
        {
            _ = _lifecycle.OnDocumentsClearingAsync(KNOWLEDGE_BASE_ID, ct);
            _ = _sources.DeleteKnowledgeBaseAsync(KNOWLEDGE_BASE_ID, ct);
            _ = _inventory.DeleteDocumentsAsync(KNOWLEDGE_BASE_ID, ct);
            _ = _inventory.UpsertKnowledgeBaseAsync(
                Arg.Is<KnowledgeBaseModel>(kb => kb.DocumentCount == 0 && kb.ChunkCount == 0), ct);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClearAsync_WhenFeatureOrSourceRemovalFails_ShouldKeepInventory(bool vectorFailure)
    {
        var ct = TestContext.Current.CancellationToken;
        if (vectorFailure)
        {
            _lifecycle.OnDocumentsClearingAsync(KNOWLEDGE_BASE_ID, ct)
                .Returns(Task.FromException(new IOException("Vector removal failed.")));
        }
        else
        {
            _sources.DeleteKnowledgeBaseAsync(KNOWLEDGE_BASE_ID, ct)
                .Returns(Task.FromException(new IOException("Source removal failed.")));
        }

        await Assert.ThrowsAsync<IOException>(() => _service.ClearAsync(KNOWLEDGE_BASE_ID, ct));

        await _inventory.DidNotReceive().DeleteDocumentsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        if (vectorFailure)
        {
            _sources.ReceivedCalls().Should().BeEmpty();
        }
    }

    [Fact]
    public async Task GetDocumentTreeAsync_WhenFileAndDirectoryShareName_ShouldPreserveBothNodes()
    {
        var ct = TestContext.Current.CancellationToken;
        _inventory.GetDocumentInventoryAsync(KNOWLEDGE_BASE_ID, ct)
            .Returns(new[] { Document("guides"), Document("guides/intro.md") });
        var query = new KnowledgeDocumentQueryService(
            new KnowledgeBaseService(_inventory, _sources, [], NullLogger<KnowledgeBaseService>.Instance), _service);

        var root = await query.GetDocumentTreeAsync("KB", ct: ct);

        root.Should().NotBeNull();
        root!.Children.Should().HaveCount(2);
        var file = root.Children.Should().ContainSingle(child => child.Name == "guides" && !child.IsDirectory).Which;
        file.DocumentId.Should().Be("guides");
        file.Children.Should().BeEmpty();
        var folder = root.Children.Should().ContainSingle(child => child.Name == "guides" && child.IsDirectory).Which;
        folder.DocumentId.Should().BeNull();
        folder.Children.Should().ContainSingle().Which.DocumentId.Should().Be("guides/intro.md");
    }

    [Fact]
    public async Task DeleteAsync_WhenKnowledgeBaseLookupUsesAlias_ShouldRemoveVectorsThenSourceThenInventory()
    {
        var ct = TestContext.Current.CancellationToken;
        var knowledgeBases = new KnowledgeBaseService(_inventory, _sources, [_lifecycle], NullLogger<KnowledgeBaseService>.Instance);

        await knowledgeBases.DeleteAsync(" KB ", ct);

        Received.InOrder(() =>
        {
            _ = _lifecycle.OnKnowledgeBaseDeletingAsync(KNOWLEDGE_BASE_ID, ct);
            _ = _sources.DeleteKnowledgeBaseAsync(KNOWLEDGE_BASE_ID, ct);
            _ = _inventory.DeleteKnowledgeBaseAsync(KNOWLEDGE_BASE_ID, ct);
        });
    }

    private static DocumentQueueItem Document(string id) => new()
    {
        Id = id, Name = id, KnowledgeBaseId = KNOWLEDGE_BASE_ID, SourceKind = KnowledgeDocumentSourceKinds.Uploaded
    };

    private static MarkdownDocument Markdown(string path) => new()
    {
        GroupKey = "group", Title = path, NavigationTitle = path, FilePath = path, RelativePath = path,
        NavigationRelativePath = path, Level = 0, FileSize = 0, LastModifiedUtc = DateTime.UnixEpoch
    };
}
