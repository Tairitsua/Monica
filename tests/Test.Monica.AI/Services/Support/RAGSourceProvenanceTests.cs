using AwesomeAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.VectorData;
using Monica.AI.KnowledgeBase.Abstractions;
using Monica.AI.KnowledgeBase.Facades;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.RAG.Facades;
using Monica.AI.RAG.Models;
using Monica.AI.RAG.Services;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Markdown.Abstractions;
using Monica.Markdown.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.Tool.Algorithms.Trees;
using NSubstitute;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Services.Support;

public sealed class RAGSourceProvenanceTests
{
    private const string DOCUMENT_ID = "shared.md";
    private const string UPLOADED_CONTENT = "# Upload\n\nThis content belongs to the uploaded source.";
    private const string FIRST_CONTENT = "# First group\n\nThis is the unrelated same-path document.";
    private const string SECOND_CONTENT = "# Second group\n\nThis content belongs to the recorded group.";

    [Fact]
    public async Task IndexDocumentAsync_WhenCallerCancels_ShouldPropagateCancellation()
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scope.Resolve<RAGIndexingFacade>().IndexDocumentAsync("source", DOCUMENT_ID, ct: cancellation.Token));
    }

    [Fact]
    public async Task CancelBatchAsync_WhenNoBatchIsActive_ShouldReturnTheOperationMessage()
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);

        var result = await scope.Resolve<RAGIndexingFacade>().CancelBatchAsync("source", scope.CancellationToken);

        result.IsSuccess().Should().BeTrue();
        result.Message.Should().Be("No active indexing task found. Cancellation treated as no-op.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndexAsync_WhenCallerUsesCaseAliases_ShouldUseRecordedSourceAndVectorIdentity(bool direct)
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        const string canonicalPath = "CaseStudy.md";
        const string aliasPath = "CASESTUDY.MD";
        const string aliasKb = " SOURCE ";
        var documents = scope.Resolve<KnowledgeDocumentFacade>();
        (await documents.UploadDocumentAsync(aliasKb, canonicalPath, UPLOADED_CONTENT)).Status.Should().Be(ResultStatus.Ok);
        (await documents.UploadDocumentAsync(aliasKb, aliasPath, "Replacement")).IsFailure().Should().BeTrue();

        var preview = await documents.GetDocumentPreviewAsync(aliasKb, aliasPath);
        preview.Status.Should().Be(ResultStatus.Ok);
        preview.Message.Should().BeNull();
        preview.Data.Should().BeEquivalentTo(new
        {
            KnowledgeBaseId = "source", DocumentId = canonicalPath, Content = UPLOADED_CONTENT
        });

        var query = scope.Resolve<IKnowledgeDocumentQueryService>();
        var content = await query.GetDocumentContentAsync(aliasKb, aliasPath, ct: scope.CancellationToken);
        content.Should().BeEquivalentTo(new
        {
            KnowledgeBaseId = "source", DocumentId = canonicalPath, Content = UPLOADED_CONTENT
        });
        var matches = await query.SearchDocumentsAsync(aliasKb, "belongs", ct: scope.CancellationToken);
        matches.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            KnowledgeBaseId = "source", DocumentId = canonicalPath, ContentAvailable = true
        });

        var indexing = scope.Resolve<RAGIndexingFacade>();
        if (direct)
        {
            await scope.Resolve<RAGDocumentIndexingService>().IndexAsync(
                aliasKb, aliasPath, canonicalPath, UPLOADED_CONTENT, ct: scope.CancellationToken);
        }
        else
        {
            (await indexing.IndexDocumentAsync(aliasKb, aliasPath, ct: scope.CancellationToken)).Status.Should().Be(ResultStatus.Ok);
        }

        var chunkView = await indexing.GetDocumentChunksAsync(aliasKb, aliasPath);
        chunkView.Status.Should().Be(ResultStatus.Ok);
        chunkView.Message.Should().BeNull();
        chunkView.Data.Should().BeEquivalentTo(new { DocumentPath = canonicalPath, OriginalText = UPLOADED_CONTENT });
        var validation = await scope.Resolve<RAGVectorStoreFacade>().ValidateAsync(aliasKb);
        validation.Status.Should().Be(ResultStatus.Ok);
        validation.Message.Should().BeNull();
        validation.Data.Should().BeEquivalentTo(new { KnowledgeBaseId = "source", WasValidated = true, HasValidVectors = true });
        var search = await scope.Resolve<RAGSearchFacade>().SearchAsync("uploaded source", [aliasKb], topK: 1, ct: scope.CancellationToken);
        search.Status.Should().Be(ResultStatus.Ok);
        search.Message.Should().BeNull();
        search.Data.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            KnowledgeBaseId = "source", DocumentId = canonicalPath, Text = UPLOADED_CONTENT
        });

        var sources = scope.Resolve<IKnowledgeDocumentSourceStore>();
        (await sources.GetContentAsync("source", canonicalPath, scope.CancellationToken)).Should().Be(UPLOADED_CONTENT);
        (await sources.GetContentAsync("source", aliasPath, scope.CancellationToken)).Should().BeNull();
        var collection = await GetVectorCollectionAsync(scope);
        var key = RAGVectorRecord.BuildStorageKey("source", canonicalPath, 0);
        (await collection.GetAsync(key, cancellationToken: scope.CancellationToken)).Should().NotBeNull();

        (await documents.RemoveDocumentAsync(aliasKb, aliasPath)).Status.Should().Be(ResultStatus.Ok);
        (await sources.GetContentAsync("source", canonicalPath, scope.CancellationToken)).Should().BeNull();
        (await collection.GetAsync(key, cancellationToken: scope.CancellationToken)).Should().BeNull();
        (await scope.Resolve<IKnowledgeBaseStore>().GetDocumentAsync("source", canonicalPath, scope.CancellationToken)).Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndexAsync_WhenMarkdownSnapshotSaveFails_ShouldNotWriteOrRemoveVectors(bool alreadyIndexed)
    {
        using var files = new FileChatStorageFixture();
        var sources = Substitute.For<IKnowledgeDocumentSourceStore>();
        await using var application = await CreateApplicationAsync(files, CreateCatalog(),
            seams => seams.With<IKnowledgeDocumentSourceStore>(sources));
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        var imported = await scope.Resolve<KnowledgeDocumentFacade>().ImportMarkdownDocumentsAsync("source", "second", [DOCUMENT_ID]);
        imported.Status.Should().Be(ResultStatus.Ok);

        var indexing = scope.Resolve<RAGDocumentIndexingService>();
        if (alreadyIndexed)
        {
            await indexing.IndexAsync("source", DOCUMENT_ID, "Markdown", FIRST_CONTENT, ct: scope.CancellationToken);
        }

        var collection = await GetVectorCollectionAsync(scope);
        var ct = scope.CancellationToken;
        sources.SaveContentAsync("source", DOCUMENT_ID, SECOND_CONTENT, ct)
            .Returns(Task.FromException(new IOException("Source snapshot write failed.")));

        await Assert.ThrowsAsync<IOException>(() =>
            indexing.IndexAsync("SOURCE", DOCUMENT_ID.ToUpperInvariant(), "Markdown", SECOND_CONTENT, ct: ct));

        var records = new List<RAGVectorRecord>();
        await foreach (var record in collection.GetAsync(record => record.DocumentPath == DOCUMENT_ID, top: 10, cancellationToken: ct))
        {
            records.Add(record);
        }

        if (alreadyIndexed)
        {
            records.Should().ContainSingle().Which.Content.Should().Be(FIRST_CONTENT);
        }
        else
        {
            records.Should().BeEmpty();
        }

        var state = await scope.Resolve<IDocumentIndexStateStore>().GetDocumentStateAsync("source", DOCUMENT_ID, ct);
        state!.Status.Should().Be(DocumentStatus.Error);
    }

    [Fact]
    public async Task IndexAsync_WhenUploadedSourceAlreadyExists_ShouldNotWriteItAgain()
    {
        using var files = new FileChatStorageFixture();
        var sources = Substitute.For<IKnowledgeDocumentSourceStore>();
        sources.GetContentAsync("source", DOCUMENT_ID, Arg.Any<CancellationToken>()).Returns(UPLOADED_CONTENT);
        await using var application = await CreateApplicationAsync(files, CreateCatalog(),
            seams => seams.With<IKnowledgeDocumentSourceStore>(sources));
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        await SeedDocumentAsync(scope, KnowledgeDocumentSourceKinds.Uploaded, null);

        await IndexAsync(scope, batch: false);

        await sources.DidNotReceive().SaveContentAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MarkDocumentFailedAsync_WhenDocumentWasRemoved_ShouldNotRestoreIt()
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        await SeedDocumentAsync(scope, KnowledgeDocumentSourceKinds.Uploaded, null);
        var states = scope.Resolve<IDocumentIndexStateStore>();
        await states.DeleteDocumentStateAsync("source", DOCUMENT_ID, scope.CancellationToken);

        await scope.Resolve<RAGIndexStateCoordinator>().MarkDocumentFailedAsync("source", DOCUMENT_ID,
            "Late indexing failure.", scope.CancellationToken);

        (await states.GetDocumentStateAsync("source", DOCUMENT_ID, scope.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task ClearPendingQueueAsync_WhenSourceDeletionFails_ShouldRetainInventoryForRetry()
    {
        using var files = new FileChatStorageFixture();
        var sources = Substitute.For<IKnowledgeDocumentSourceStore>();
        sources.DeleteContentAsync("source", DOCUMENT_ID, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new IOException("Source deletion failed.")));
        await using var application = await CreateApplicationAsync(files, CreateCatalog(),
            seams => seams.With<IKnowledgeDocumentSourceStore>(sources));
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        await SeedDocumentAsync(scope, KnowledgeDocumentSourceKinds.Uploaded, null);
        var states = scope.Resolve<IDocumentIndexStateStore>();
        var indexing = scope.Resolve<RAGIndexingFacade>();

        (await indexing.ClearPendingQueueAsync(" SOURCE ")).IsFailure().Should().BeTrue();
        (await states.GetDocumentStateAsync("source", DOCUMENT_ID, scope.CancellationToken)).Should().NotBeNull();

        sources.DeleteContentAsync("source", DOCUMENT_ID, Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var cleared = await indexing.ClearPendingQueueAsync(" SOURCE ");
        cleared.Status.Should().Be(ResultStatus.Ok);
        cleared.Message.Should().BeNull();
        cleared.Data.Should().Be(1);
        (await states.GetDocumentStateAsync("source", DOCUMENT_ID, scope.CancellationToken)).Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveDocumentAsync_WhenVectorBackendFails_ShouldRetainSourceAndInventory(bool failResolution)
    {
        using var files = new FileChatStorageFixture();
        var vectors = Substitute.For<VectorStore>();
        var failure = new InvalidOperationException("Vector backend failed.");
        if (failResolution)
        {
            vectors.GetCollection<Guid, RAGVectorRecord>("monica_rag_source", Arg.Any<VectorStoreCollectionDefinition>())
                .Returns(_ => throw failure);
        }
        else
        {
            var collection = Substitute.For<VectorStoreCollection<Guid, RAGVectorRecord>>();
            vectors.GetCollection<Guid, RAGVectorRecord>("monica_rag_source", Arg.Any<VectorStoreCollectionDefinition>())
                .Returns(collection);
            collection.CollectionExistsAsync(Arg.Any<CancellationToken>()).Returns(true);
            collection.DeleteAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException(failure));
        }
        var sources = Substitute.For<IKnowledgeDocumentSourceStore>();
        await using var application = await CreateApplicationAsync(files, CreateCatalog(), seams =>
        {
            seams.With<VectorStore>(vectors);
            seams.With<IKnowledgeDocumentSourceStore>(sources);
        });
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        await SeedIndexedDocumentAsync(scope);

        var result = await scope.Resolve<KnowledgeDocumentFacade>().RemoveDocumentAsync("SOURCE", DOCUMENT_ID);

        result.IsFailure().Should().BeTrue();
        result.Message.Should().Contain("Failed to remove document.");
        await sources.DidNotReceive().DeleteContentAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        (await scope.Resolve<IDocumentIndexStateStore>().GetDocumentStateAsync("source", DOCUMENT_ID, scope.CancellationToken))
            .Should().NotBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveDocumentAsync_WhenVectorCollectionIsMissingOrBindingUnconfigured_ShouldNotCreateIt(bool bound)
    {
        using var files = new FileChatStorageFixture();
        var vectors = Substitute.For<VectorStore>();
        var collection = Substitute.For<VectorStoreCollection<Guid, RAGVectorRecord>>();
        vectors.GetCollection<Guid, RAGVectorRecord>("monica_rag_source", Arg.Any<VectorStoreCollectionDefinition>())
            .Returns(collection);
        collection.CollectionExistsAsync(Arg.Any<CancellationToken>()).Returns(false);
        await using var application = await CreateApplicationAsync(files, CreateCatalog(),
            seams => seams.With<VectorStore>(vectors));
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope, bound);
        await SeedIndexedDocumentAsync(scope);

        var result = await scope.Resolve<KnowledgeDocumentFacade>().RemoveDocumentAsync("SOURCE", DOCUMENT_ID);

        result.Status.Should().Be(ResultStatus.Ok);
        await collection.DidNotReceive().EnsureCollectionExistsAsync(Arg.Any<CancellationToken>());
        if (!bound)
        {
            _ = vectors.DidNotReceive().GetCollection<Guid, RAGVectorRecord>(Arg.Any<string>(), Arg.Any<VectorStoreCollectionDefinition>());
        }
        (await scope.Resolve<IDocumentIndexStateStore>().GetDocumentStateAsync("source", DOCUMENT_ID, scope.CancellationToken))
            .Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndexDocumentAsync_WhenUploadSharesMarkdownPath_ShouldKeepUploadedContentAndProvenance(bool batch)
    {
        using var files = new FileChatStorageFixture();
        var catalog = CreateCatalog();
        await using var application = await CreateApplicationAsync(files, catalog);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        var uploaded = await scope.Resolve<KnowledgeDocumentFacade>().UploadDocumentAsync("source", DOCUMENT_ID, UPLOADED_CONTENT);
        uploaded.Status.Should().Be(ResultStatus.Ok);
        await AssertSourcePreviewAsync(scope, UPLOADED_CONTENT, KnowledgeDocumentSourceKinds.Uploaded, null);

        await IndexAsync(scope, batch);

        var state = await scope.Resolve<IDocumentIndexStateStore>().GetDocumentStateAsync("source", DOCUMENT_ID, scope.CancellationToken);
        state.Should().NotBeNull();
        state!.Status.Should().Be(DocumentStatus.Done);
        state.SourceKind.Should().Be(KnowledgeDocumentSourceKinds.Uploaded);
        state.SourceGroupKey.Should().BeNull();
        (await scope.Resolve<IKnowledgeDocumentSourceStore>().GetContentAsync("source", DOCUMENT_ID, scope.CancellationToken))
            .Should().Be(UPLOADED_CONTENT);
        await AssertChunkViewAsync(scope, UPLOADED_CONTENT, KnowledgeDocumentSourceKinds.Uploaded, null, isPreview: false);
        await AssertSourcePreviewAsync(scope, UPLOADED_CONTENT, KnowledgeDocumentSourceKinds.Uploaded, null);
        await AssertSearchAsync(scope, UPLOADED_CONTENT);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndexDocumentAsync_WhenMarkdownPathsOverlapAcrossGroups_ShouldUseRecordedGroupForPreviewAndIndex(bool batch)
    {
        using var files = new FileChatStorageFixture();
        var catalog = CreateCatalog();
        await using var application = await CreateApplicationAsync(files, catalog);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        var imported = await scope.Resolve<KnowledgeDocumentFacade>().ImportMarkdownDocumentsAsync("source", "second", [DOCUMENT_ID]);
        imported.Status.Should().Be(ResultStatus.Ok);
        imported.Message.Should().BeNull();
        imported.Data.Should().NotBeNull();
        var importDetails = imported.Data!;
        importDetails.AddedCount.Should().Be(1);
        importDetails.SkippedCount.Should().Be(0);
        await AssertSourcePreviewAsync(scope, SECOND_CONTENT, KnowledgeDocumentSourceKinds.Markdown, "second");
        await AssertChunkViewAsync(scope, SECOND_CONTENT, KnowledgeDocumentSourceKinds.Markdown, "second", isPreview: true);

        await IndexAsync(scope, batch);

        var state = await scope.Resolve<IDocumentIndexStateStore>().GetDocumentStateAsync("source", DOCUMENT_ID, scope.CancellationToken);
        state.Should().NotBeNull();
        state!.Status.Should().Be(DocumentStatus.Done);
        state.SourceKind.Should().Be(KnowledgeDocumentSourceKinds.Markdown);
        state.SourceGroupKey.Should().Be("second");
        (await scope.Resolve<IKnowledgeDocumentSourceStore>().GetContentAsync("source", DOCUMENT_ID, scope.CancellationToken))
            .Should().Be(SECOND_CONTENT);
        await AssertChunkViewAsync(scope, SECOND_CONTENT, KnowledgeDocumentSourceKinds.Markdown, "second", isPreview: false);
        await AssertSourcePreviewAsync(scope, SECOND_CONTENT, KnowledgeDocumentSourceKinds.Markdown, "second");
        await AssertSearchAsync(scope, SECOND_CONTENT);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("second")]
    [InlineData("unavailable")]
    public async Task StartBatchAsync_WhenRecordedMarkdownSourceIsMissing_ShouldFailWithoutBorrowingAnotherGroup(string? group)
    {
        using var files = new FileChatStorageFixture();
        var catalog = CreateCatalog(includeSecondDocument: false);
        await using var application = await CreateApplicationAsync(files, catalog);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        await SeedDocumentAsync(scope, KnowledgeDocumentSourceKinds.Markdown, group);
        await AssertSourcePreviewMissingAsync(scope);

        var preview = await scope.Resolve<RAGIndexingFacade>().GetDocumentChunksAsync("source", DOCUMENT_ID);
        preview.Status.Should().NotBe(ResultStatus.Ok);
        preview.Message.Should().NotBeNullOrWhiteSpace();
        preview.Data.Should().BeNull();
        var indexed = await scope.Resolve<RAGIndexingFacade>().StartBatchAsync("source", [DOCUMENT_ID], ct: scope.CancellationToken);
        indexed.Status.Should().NotBe(ResultStatus.Ok);
        indexed.Message.Should().Contain("completed with errors");

        var state = await scope.Resolve<IDocumentIndexStateStore>().GetDocumentStateAsync("source", DOCUMENT_ID, scope.CancellationToken);
        state.Should().NotBeNull();
        state!.Status.Should().Be(DocumentStatus.Error);
        state.SourceKind.Should().Be(KnowledgeDocumentSourceKinds.Markdown);
        state.SourceGroupKey.Should().Be(group);
        state.ErrorMessage.Should().NotBeNullOrWhiteSpace();
        (await scope.Resolve<IKnowledgeDocumentSourceStore>().GetContentAsync("source", DOCUMENT_ID, scope.CancellationToken))
            .Should().BeNull();
    }

    [Theory]
    [InlineData(KnowledgeDocumentSourceKinds.Uploaded, null)]
    [InlineData(KnowledgeDocumentSourceKinds.Uploaded, "first")]
    [InlineData(KnowledgeDocumentSourceKinds.Unknown, null)]
    [InlineData(KnowledgeDocumentSourceKinds.Unknown, "first")]
    public async Task StartBatchAsync_WhenNonMarkdownSourceIsMissing_ShouldFailInsteadOfUsingCatalogContent(string sourceKind, string? group)
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        await SeedDocumentAsync(scope, sourceKind, group);
        await AssertSourcePreviewMissingAsync(scope);

        var preview = await scope.Resolve<RAGIndexingFacade>().GetDocumentChunksAsync("source", DOCUMENT_ID);
        preview.Status.Should().NotBe(ResultStatus.Ok);
        preview.Message.Should().Contain("Failed to load chunks");
        preview.Data.Should().BeNull();
        var indexed = await scope.Resolve<RAGIndexingFacade>().StartBatchAsync("source", [DOCUMENT_ID], ct: scope.CancellationToken);
        indexed.Status.Should().NotBe(ResultStatus.Ok);
        indexed.Message.Should().Contain("completed with errors");

        var state = await scope.Resolve<IDocumentIndexStateStore>().GetDocumentStateAsync("source", DOCUMENT_ID, scope.CancellationToken);
        state.Should().NotBeNull();
        state!.Status.Should().Be(DocumentStatus.Error);
        state.SourceKind.Should().Be(sourceKind);
        state.SourceGroupKey.Should().Be(group);
        (await scope.Resolve<IKnowledgeDocumentSourceStore>().GetContentAsync("source", DOCUMENT_ID, scope.CancellationToken))
            .Should().BeNull();
    }

    [Fact]
    public async Task GetDocumentChunksAsync_WhenStoredSourceHasUnknownProvenance_ShouldPreserveItWithoutCatalogEnrichment()
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        await SeedDocumentAsync(scope, KnowledgeDocumentSourceKinds.Unknown, null);
        await scope.Resolve<IKnowledgeDocumentSourceStore>().SaveContentAsync("source", DOCUMENT_ID, UPLOADED_CONTENT, scope.CancellationToken);
        await AssertSourcePreviewAsync(scope, UPLOADED_CONTENT, KnowledgeDocumentSourceKinds.Unknown, null);

        await AssertChunkViewAsync(scope, UPLOADED_CONTENT, KnowledgeDocumentSourceKinds.Unknown, null, isPreview: false);
        await IndexAsync(scope, batch: false);
        await AssertSourcePreviewAsync(scope, UPLOADED_CONTENT, KnowledgeDocumentSourceKinds.Unknown, null);
        await AssertChunkViewAsync(scope, UPLOADED_CONTENT, KnowledgeDocumentSourceKinds.Unknown, null, isPreview: false);
    }

    [Fact]
    public async Task GetDocumentChunksAsync_WhenCatalogPathIsAbsentFromInventory_ShouldRejectUnownedDocument()
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);

        await AssertSourcePreviewMissingAsync(scope);
        var result = await scope.Resolve<RAGIndexingFacade>().GetDocumentChunksAsync("source", DOCUMENT_ID);

        result.Status.Should().NotBe(ResultStatus.Ok);
        result.Message.Should().Contain("Failed to load chunks");
        result.Data.Should().BeNull();
    }

    [Theory]
    [InlineData(KnowledgeDocumentSourceKinds.Markdown, "unavailable")]
    [InlineData(KnowledgeDocumentSourceKinds.Uploaded, "first")]
    [InlineData(KnowledgeDocumentSourceKinds.Unknown, "first")]
    public async Task GetDocumentPreviewAsync_WhenStoredSourceExists_ShouldKeepSnapshotAndRecordedProvenance(string sourceKind, string group)
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        await SeedDocumentAsync(scope, sourceKind, group);
        await scope.Resolve<IKnowledgeDocumentSourceStore>().SaveContentAsync("source", DOCUMENT_ID, UPLOADED_CONTENT, scope.CancellationToken);

        await AssertSourcePreviewAsync(scope, UPLOADED_CONTENT, sourceKind, group);
    }

    [Fact]
    public async Task SearchAsync_WhenBatchIndexesMultipleCjkDocumentNames_ShouldPreserveEveryIdentityAndAggregateCount()
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        string[] names = ["知识甲.md", "知识乙.md", "知识丙.md"];
        int[] sections = [5, 2, 5];
        for (var index = 0; index < names.Length; index++)
        {
            var content = string.Join("\n\n", Enumerable.Range(0, sections[index])
                .Select(section => $"# Section {section}\n\nRecorded content for {names[index]} section {section}."));
            var uploaded = await scope.Resolve<KnowledgeDocumentFacade>().UploadDocumentAsync("source", names[index], content);
            uploaded.Status.Should().Be(ResultStatus.Ok);
        }

        var indexed = await scope.Resolve<RAGIndexingFacade>().StartBatchAsync("source", names, maxConcurrency: 3, ct: scope.CancellationToken);
        indexed.Status.Should().Be(ResultStatus.Ok);
        indexed.Message.Should().NotBeNullOrWhiteSpace();
        var inventory = await scope.Resolve<KnowledgeDocumentFacade>().GetDocumentInventoryAsync("source");
        inventory.Status.Should().Be(ResultStatus.Ok);
        inventory.Message.Should().BeNull();
        inventory.Data.Should().NotBeNull();
        var documents = inventory.Data!;
        documents.Should().HaveCount(names.Length).And.OnlyContain(row => row.Status == DocumentStatus.Done);
        var totalChunks = documents.Sum(row => row.ChunkCount);
        totalChunks.Should().BeGreaterThan(names.Length);
        var knowledgeBase = await scope.Resolve<KnowledgeBaseFacade>().GetByIdAsync("source");
        knowledgeBase.Status.Should().Be(ResultStatus.Ok);
        knowledgeBase.Message.Should().BeNull();
        knowledgeBase.Data.Should().NotBeNull();
        var aggregate = knowledgeBase.Data!;
        aggregate.DocumentCount.Should().Be(names.Length);
        aggregate.ChunkCount.Should().Be(totalChunks);

        // Fake embeddings have arbitrary rank; request all records and assert identity and persisted content.
        var search = await scope.Resolve<RAGSearchFacade>().SearchAsync("Recorded content", ["source"], topK: totalChunks, ct: scope.CancellationToken);
        search.Status.Should().Be(ResultStatus.Ok);
        search.Message.Should().BeNull();
        search.Data.Should().NotBeNull();
        var results = search.Data!;
        results.Should().HaveCount(totalChunks);
        foreach (var document in documents)
        {
            var hits = results.Where(hit => hit.DocumentId == document.Id).ToList();
            hits.Should().HaveCount(document.ChunkCount);
            hits.Should().OnlyContain(hit => hit.KnowledgeBaseId == "source" && hit.SourceName == document.Name);
            hits.Select(hit => hit.ChunkIndex).Should().OnlyHaveUniqueItems();
        }
    }

    [Fact]
    public async Task GetCollectionReadinessAsync_WhenInventoryContainsDifferentStates_ShouldRetainVectorEvidence()
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        var documents = scope.Resolve<KnowledgeDocumentFacade>();
        (await documents.UploadDocumentAsync("source", DOCUMENT_ID, UPLOADED_CONTENT)).Status.Should().Be(ResultStatus.Ok);
        (await documents.UploadDocumentAsync("source", "unrouted.pdf", "Recorded source")).Status.Should().Be(ResultStatus.Ok);
        await IndexAsync(scope, batch: false);

        var result = await scope.Resolve<RAGIndexingFacade>().GetCollectionReadinessAsync(ct: scope.CancellationToken);

        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().BeNull();
        var reading = result.Data!.Should().ContainSingle().Which;
        reading.Collection.Id.Should().Be("source");
        reading.Documents.Should().ContainSingle(item => item.Status == DocumentStatus.Done)
            .Which.ChunkerId.Should().Be("markdown-production");
        reading.Documents.Should().ContainSingle(item => item.Status == DocumentStatus.Pending)
            .Which.Id.Should().Be("unrouted.pdf");
        reading.Validation.Should().BeEquivalentTo(new
        {
            WasValidated = true, HasValidVectors = true, IndexedDocumentCount = 1
        });
        reading.BatchActive.Should().BeFalse();
    }

    [Fact]
    public async Task SearchAsync_WhenUnindexedBoundCollectionUsesDifferentDimensions_ShouldSkipIt()
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        (await scope.Resolve<KnowledgeDocumentFacade>().UploadDocumentAsync("source", DOCUMENT_ID, UPLOADED_CONTENT))
            .Status.Should().Be(ResultStatus.Ok);
        var search = scope.Resolve<RAGSearchFacade>();
        var embeddingOverride = new RAGSearchEmbeddingOverride("comparison", "comparison-embeddings");

        var skipped = await search.SearchAsync("source content", ["source"],
            embeddingOverride: embeddingOverride, ct: scope.CancellationToken);

        skipped.Status.Should().Be(ResultStatus.Ok);
        skipped.Message.Should().BeNull();
        skipped.Data.Should().NotBeNull().And.BeEmpty();

        await IndexAsync(scope, batch: false);
        var incompatible = await search.SearchAsync("source content", ["source"],
            embeddingOverride: embeddingOverride, ct: scope.CancellationToken);
        incompatible.IsFailure().Should().BeTrue();
        incompatible.Message.Should().Contain("Search failed.");
        incompatible.Data.Should().BeNull();
    }

    [Fact]
    public async Task GetManagementStateAsync_WhenInventoryContainsUnroutedExtension_ShouldReportItsScopeAndLivePolicy()
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(files, CreateCatalog());
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        await CreateKnowledgeBaseAsync(scope);
        (await scope.Resolve<KnowledgeDocumentFacade>().UploadDocumentAsync("source", "runbook.PDF", "Recorded source"))
            .Status.Should().Be(ResultStatus.Ok);

        var result = await scope.Resolve<ChunkerFacade>().GetManagementStateAsync();

        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().BeNull();
        result.Data.Should().NotBeNull();
        var management = result.Data!;
        var extension = management.Extensions.Should().ContainSingle().Which;
        extension.Extension.Should().Be(".pdf");
        extension.DocumentCount.Should().Be(1);
        extension.IndexedCount.Should().Be(0);
        extension.KnowledgeBaseIds.Should().ContainSingle().Which.Should().Be("source");
        management.Routes.Should().NotContain(route => route.Extension == extension.Extension);
        management.Chunkers.Should().ContainSingle(chunker => chunker.ChunkerId == "markdown-production")
            .Which.WindowPolicy.Should().BeEquivalentTo(new
            {
                TargetCharacters = 1300, FirstHeadingLevel = 1, LastHeadingLevel = 6
            });
    }

    private static Task<MonicaTestApplication> CreateApplicationAsync(FileChatStorageFixture files, IMarkdownDocumentCatalog catalog,
        Action<ISeamReplacementBuilder>? configureSeams = null)
        => new SourceTestApplicationFactory(files.Options.Value.StorageRootPath).CreateAsync(
            seams =>
            {
                seams.With<IMarkdownDocumentCatalog>(catalog);
                configureSeams?.Invoke(seams);
            }, TestContext.Current.CancellationToken);

    private static async Task CreateKnowledgeBaseAsync(MonicaTestScope scope, bool bind = true)
    {
        var created = await scope.Resolve<KnowledgeBaseFacade>().CreateAsync("source", "Source provenance");
        created.Status.Should().Be(ResultStatus.Ok);
        created.Message.Should().BeNull();
        created.Data.Should().NotBeNull();
        created.Data!.Id.Should().Be("source");
        if (bind)
        {
            var bound = await scope.Resolve<EmbeddingModelFacade>().SetKnowledgeBaseEmbeddingModelAsync("source", "Fake", "Fake-Embeddings-384d");
            bound.Status.Should().Be(ResultStatus.Ok);
        }
    }

    private static Task SeedDocumentAsync(MonicaTestScope scope, string sourceKind, string? group)
        => scope.Resolve<IDocumentIndexStateStore>().UpsertDocumentStateAsync(new DocumentIndexState
        {
            KnowledgeBaseId = "source", DocumentPath = DOCUMENT_ID, DocumentName = "Recorded source",
            SourceKind = sourceKind, SourceGroupKey = group
        }, scope.CancellationToken);

    private static Task SeedIndexedDocumentAsync(MonicaTestScope scope)
        => scope.Resolve<IDocumentIndexStateStore>().UpsertDocumentStateAsync(new DocumentIndexState
        {
            KnowledgeBaseId = "source", DocumentPath = DOCUMENT_ID, DocumentName = DOCUMENT_ID,
            SourceKind = KnowledgeDocumentSourceKinds.Uploaded, Status = DocumentStatus.Done, ChunkCount = 1
        }, scope.CancellationToken);

    private static async Task<VectorStoreCollection<Guid, RAGVectorRecord>> GetVectorCollectionAsync(MonicaTestScope scope)
    {
        var kb = (await scope.Resolve<IDocumentIndexStateStore>().GetKnowledgeBaseAsync("source", scope.CancellationToken))!;
        var binding = await scope.Resolve<RAGEmbeddingBindingResolver>().ResolveAsync(kb, scope.CancellationToken);
        return await scope.Resolve<RAGVectorCollectionCoordinator>().GetOrCreateCollectionAsync(kb, binding, scope.CancellationToken);
    }

    private static async Task IndexAsync(MonicaTestScope scope, bool batch)
    {
        var facade = scope.Resolve<RAGIndexingFacade>();
        var result = batch
            ? await facade.StartBatchAsync("source", [DOCUMENT_ID], ct: scope.CancellationToken)
            : await facade.IndexDocumentAsync("source", DOCUMENT_ID, ct: scope.CancellationToken);
        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().NotBeNullOrWhiteSpace();
    }

    private static async Task AssertChunkViewAsync(MonicaTestScope scope, string content, string kind, string? group, bool isPreview)
    {
        var result = await scope.Resolve<RAGIndexingFacade>().GetDocumentChunksAsync("source", DOCUMENT_ID);
        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().BeNull();
        result.Data.Should().NotBeNull();
        var view = result.Data!;
        view.DocumentPath.Should().Be(DOCUMENT_ID);
        view.OriginalText.Should().Be(content);
        view.SourceKind.Should().Be(kind);
        view.SourceGroupKey.Should().Be(group);
        view.IsPreview.Should().Be(isPreview);
        view.Chunks.Should().NotBeEmpty();
    }

    private static async Task AssertSourcePreviewAsync(MonicaTestScope scope, string content, string kind, string? group)
    {
        var result = await scope.Resolve<KnowledgeDocumentFacade>().GetDocumentPreviewAsync("source", DOCUMENT_ID);
        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().BeNull();
        result.Data.Should().NotBeNull();
        var preview = result.Data!;
        preview.KnowledgeBaseId.Should().Be("source");
        preview.DocumentId.Should().Be(DOCUMENT_ID);
        preview.Content.Should().Be(content);
        preview.SourceKind.Should().Be(kind);
        preview.SourceGroupKey.Should().Be(group);
    }

    private static async Task AssertSourcePreviewMissingAsync(MonicaTestScope scope)
    {
        var result = await scope.Resolve<KnowledgeDocumentFacade>().GetDocumentPreviewAsync("source", DOCUMENT_ID);
        result.Status.Should().NotBe(ResultStatus.Ok);
        result.Message.Should().NotBeNullOrWhiteSpace();
        result.Data.Should().BeNull();
    }

    private static async Task AssertSearchAsync(MonicaTestScope scope, string content)
    {
        var result = await scope.Resolve<RAGSearchFacade>().SearchAsync("source content", ["source"], topK: 1, ct: scope.CancellationToken);
        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().BeNull();
        result.Data.Should().NotBeNull();
        var hit = result.Data!.Should().ContainSingle().Which;
        hit.KnowledgeBaseId.Should().Be("source");
        hit.DocumentId.Should().Be(DOCUMENT_ID);
        hit.ChunkIndex.Should().Be(0);
        hit.Text.Should().Be(content);
        hit.ScoreKind.Should().Be(TextSearchScoreKind.VectorSimilarity);
        hit.Score.Should().NotBeNull();
        hit.SimilarityScore.Should().Be(hit.Score);
    }

    [Fact]
    public void FindBySourcePath_ShouldUseTheFirstPhysicalMatchInTheCurrentGroupScan()
    {
        var first = Document("docs", "en-US/shared.md");
        var next = Document("docs", "en-US/SHARED.md");
        var group = Group("docs", first, next);

        Assert.Same(first, group.FindBySourcePath("EN-us/SHARED.MD"));
        Assert.Null(group.FindBySourcePath(DOCUMENT_ID));
        Assert.Same(next, Group("docs", next).FindBySourcePath(first.RelativePath));
    }

    private static IMarkdownDocumentCatalog CreateCatalog(bool includeSecondDocument = true)
    {
        var catalog = Substitute.For<IMarkdownDocumentCatalog>();
        var first = Document("first");
        var second = Document("second");
        List<MarkdownDocumentGroup> groups = [Group("first", first), Group("second", includeSecondDocument ? [second] : [])];
        catalog.GetAllDocumentGroupsAsync().Returns(groups);
        foreach (var group in groups)
        {
            catalog.GetDocumentGroupAsync(group.Key).Returns(group);
            catalog.GetDocumentsAsync(group.Key).Returns(group.Documents.ToList());
        }
        catalog.GetDocumentGroupAsync("unavailable").Returns(
            Task.FromException<MarkdownDocumentGroup>(new KeyNotFoundException("Recorded group unavailable.")));
        catalog.GetDocumentContentAsync(first).Returns(FIRST_CONTENT);
        catalog.GetDocumentContentAsync(second).Returns(SECOND_CONTENT);
        // A real global-path fallback could select the unrelated first group. Make that collision return
        // valid content, so missing recorded owners cannot pass merely because an unconfigured seam fails.
        catalog.GetDocumentByPathAsync(DOCUMENT_ID).Returns(first);
        catalog.GetDocumentContentByPathAsync(DOCUMENT_ID).Returns(FIRST_CONTENT);
        return catalog;
    }

    private static MarkdownDocument Document(string group, string path = DOCUMENT_ID) => new()
    {
        GroupKey = group, Title = group, NavigationTitle = group,
        FilePath = Path.Combine(Path.GetTempPath(), group, path), RelativePath = path,
        NavigationRelativePath = DOCUMENT_ID, Level = 0, FileSize = 100,
        LastModifiedUtc = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)
    };

    private static MarkdownDocumentGroup Group(string key, params MarkdownDocument[] documents) => new()
    {
        Key = key, Title = key, BasePath = Path.Combine(Path.GetTempPath(), key), IsValid = true,
        DocumentCount = documents.Length, Documents = documents,
        RootNode = new TreeNode<MarkdownDocumentNodeData>(new MarkdownDocumentNodeData(key, IsDocument: false))
    };

    private sealed class SourceTestApplicationFactory(string root) : MonicaTestApplicationFactory<RAGSourceProvenanceTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(AIPermissions.Group).AllowAnonymous());
            builder.AddAuthorization(auth => auth.ForGroup(KnowledgeBasePermissions.Group).AllowAnonymous());
            builder.AddAuthorization(auth => auth.ForGroup(RAGPermissions.Group).AllowAnonymous());
            builder.AddAI(options => options.StorageRootPath = root);
            builder.AddKnowledgeBase(options =>
            {
                options.DocumentIndexStateStoreFilePath = Path.Combine(root, "rag", "state.json");
                options.UploadedDocumentSourceRootPath = Path.Combine(root, "rag", "sources");
            });
            builder.AddRAG(options => options.ChunkerRoutingStoreFilePath = Path.Combine(root, "rag", "routes.json"))
                .UseVectorStoreInMemoryProvider().AddFakeEmbeddingsModel()
                .AddFakeEmbeddingsModel(128, "comparison", "comparison-embeddings")
                .Configure(options => options.ProductionChunkerTargetChars = 1300);
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
        }
    }
}
