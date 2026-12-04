using Monica.AI.KnowledgeBase.Abstractions;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.KnowledgeBase.Services;
using Monica.Markdown.Abstractions;
using NSubstitute;
using KnowledgeBaseModel = Monica.AI.KnowledgeBase.Models.KnowledgeBase;

namespace Test.Monica.AI.KnowledgeBase.Services;

public sealed class KnowledgeDocumentServiceTests
{
    private const string KNOWLEDGE_BASE_ID = "kb";
    private const string CONTENT = "# Recorded\n\nUploaded source content.";

    [Theory]
    [InlineData("..")]
    [InlineData("../note.md")]
    [InlineData("..\\note.md")]
    [InlineData("folder/note.md")]
    [InlineData("folder\\note.md")]
    [InlineData("/note.md")]
    [InlineData("C:\\note.md")]
    public async Task UploadAsync_WhenFileNameIsNotAPlainFileName_ShouldRejectBeforeRecordingInventory(string fileName)
    {
        var (service, inventory, sources) = CreateService();

        var act = () => service.UploadAsync(KNOWLEDGE_BASE_ID, fileName, CONTENT, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArgumentException>(act);
        await inventory.DidNotReceive().AddPendingDocumentsAsync(
            Arg.Any<string>(), Arg.Any<IEnumerable<DocumentIndexState>>(), Arg.Any<CancellationToken>());
        await sources.DidNotReceive().SaveContentAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UploadAsync_WhenFileNameIsPlain_ShouldRecordItAndSaveUnderTheKnowledgeBaseId()
    {
        var (service, inventory, sources) = CreateService();
        const string fileName = "知识 库#1(终稿).md";

        await service.UploadAsync(KNOWLEDGE_BASE_ID, $"  {fileName}  ", CONTENT, TestContext.Current.CancellationToken);

        await inventory.Received(1).AddPendingDocumentsAsync(
            KNOWLEDGE_BASE_ID,
            Arg.Is<IEnumerable<DocumentIndexState>>(documents => documents.Single().DocumentPath == fileName),
            Arg.Any<CancellationToken>());
        await sources.Received(1).SaveContentAsync(KNOWLEDGE_BASE_ID, fileName, CONTENT, Arg.Any<CancellationToken>());
    }

    private static (KnowledgeDocumentService Service, IKnowledgeBaseStore Inventory, IKnowledgeDocumentSourceStore Sources)
        CreateService()
    {
        var inventory = Substitute.For<IKnowledgeBaseStore>();
        inventory.GetKnowledgeBaseAsync(KNOWLEDGE_BASE_ID, Arg.Any<CancellationToken>()).Returns(new KnowledgeBaseModel
        {
            Id = KNOWLEDGE_BASE_ID, Name = "Knowledge base"
        });
        inventory.AddPendingDocumentsAsync(
                Arg.Any<string>(), Arg.Any<IEnumerable<DocumentIndexState>>(), Arg.Any<CancellationToken>())
            .Returns(new KnowledgeBaseDocumentImportResult(AddedCount: 1, SkippedCount: 0));
        var sources = Substitute.For<IKnowledgeDocumentSourceStore>();
        var service = new KnowledgeDocumentService(
            inventory, sources, Substitute.For<IMarkdownDocumentCatalog>(), []);
        return (service, inventory, sources);
    }
}
