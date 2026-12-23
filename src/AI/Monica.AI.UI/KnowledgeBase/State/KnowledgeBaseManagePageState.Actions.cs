using Microsoft.AspNetCore.Components.Forms;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.UI.KnowledgeBase.Components;
using Monica.Core.Results;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.AI.UI.KnowledgeBase.State;

public sealed partial class KnowledgeBaseManagePageState
{
    /// <summary>
    /// Deletes the current knowledge-base selection if present.
    /// </summary>
    public Task DeleteSelectedKnowledgeBaseAsync()
        => _session.RunAsync(() => DeleteSelectedKnowledgeBaseAsyncCore(), selectionBound: true);

    private async Task DeleteSelectedKnowledgeBaseAsyncCore()
    {
        _session.CheckCurrent();
        var originKnowledgeBase = SelectedKnowledgeBase;
        if (originKnowledgeBase is null)
        {
            return;
        }

        await DeleteKnowledgeBaseAsync(originKnowledgeBase);
        _session.CheckCurrent();
    }

    /// <summary>
    /// Deletes one knowledge base after confirmation.
    /// </summary>
    public Task DeleteKnowledgeBaseAsync(Monica.AI.KnowledgeBase.Models.KnowledgeBase knowledgeBase)
        => _session.RunAsync(() => DeleteKnowledgeBaseAsyncCore(knowledgeBase), selectionBound: true);

    private async Task DeleteKnowledgeBaseAsyncCore(Monica.AI.KnowledgeBase.Models.KnowledgeBase knowledgeBase)
    {
        _session.CheckCurrent();
        var originKnowledgeBase = SelectedKnowledgeBase;
        var confirmed = await _session.ConfirmAsync(
            _localizer["Common:Confirm"],
            _localizer["KnowledgeBase:Manage:DeleteConfirm", knowledgeBase.Name],
            confirmLabel: _localizer["Common:Delete"]);
        _session.CheckCurrent();

        if (!confirmed)
        {
            return;
        }

        var deleteResult = await _knowledgeBaseFacade.DeleteAsync(knowledgeBase.Id);
        _session.CheckCurrent();

        var error = deleteResult;
        if (deleteResult.IsFailure())
        {
            _notices.Publish($"{_localizer["Common:Error"]}: {error.Message}", MoNoticeKind.Error);
            return;
        }

        _notices.Publish(_localizer["Common:Success"], MoNoticeKind.Success);
        if (string.Equals(originKnowledgeBase?.Id, knowledgeBase.Id, StringComparison.OrdinalIgnoreCase))
        {
            SelectedKnowledgeBase = null;
            _session.AdvanceSelection();
            DocumentInventory = [];
        }

        await LoadKnowledgeBasesAsync();
        _session.CheckCurrent();
        NotifyStateChanged();
    }

    /// <summary>
    /// Opens the create knowledge-base dialog.
    /// </summary>
    public Task ShowCreateKnowledgeBaseDialogAsync()
        => _session.RunAsync(() => ShowCreateKnowledgeBaseDialogAsyncCore(), selectionBound: false);

    private async Task ShowCreateKnowledgeBaseDialogAsyncCore()
    {
        _session.CheckCurrent();
        var result = await _session.ShowAsync<CreateKnowledgeBaseDialog>(
            _localizer["RAG:Manage:CreateDialog:Title"],
            new Dictionary<string, object?>(),
            new MoDialogOptions { Width = "36rem" });
        _session.CheckCurrent();

        if (result is not { Accepted: true, Value: KnowledgeBaseDialogResult data })
        {
            return;
        }

        var createResult = await _knowledgeBaseFacade.CreateAsync(data.Id, data.Name, data.Description);
        _session.CheckCurrent();

        var error = createResult;
        if (createResult.IsFailure())
        {
            _notices.Publish($"{_localizer["Common:Error"]}: {error.Message}", MoNoticeKind.Error);
            return;
        }

        _notices.Publish(_localizer["Common:Success"], MoNoticeKind.Success);
        await LoadKnowledgeBasesAsync();
        _session.CheckCurrent();
    }

    /// <summary>
    /// Opens the edit knowledge-base dialog for the current selection.
    /// </summary>
    public Task ShowEditKnowledgeBaseDialogAsync()
        => _session.RunAsync(() => ShowEditKnowledgeBaseDialogAsyncCore(), selectionBound: true);

    private async Task ShowEditKnowledgeBaseDialogAsyncCore()
    {
        _session.CheckCurrent();
        var originKnowledgeBase = SelectedKnowledgeBase;
        if (originKnowledgeBase is null)
        {
            return;
        }

        var parameters = new Dictionary<string, object?>
        {
            { nameof(CreateKnowledgeBaseDialog.InitialId), originKnowledgeBase.Id },
            { nameof(CreateKnowledgeBaseDialog.InitialName), originKnowledgeBase.Name },
            { nameof(CreateKnowledgeBaseDialog.InitialDescription), originKnowledgeBase.Description },
            { nameof(CreateKnowledgeBaseDialog.SubmitText), _localizer["Common:Actions:Save"].Value },
            { nameof(CreateKnowledgeBaseDialog.IsIdReadOnly), true }
        };

        var result = await _session.ShowAsync<CreateKnowledgeBaseDialog>(
            _localizer["RAG:Manage:EditDialog:Title"],
            parameters,
            new MoDialogOptions { Width = "36rem" });
        _session.CheckCurrent();

        if (result is not { Accepted: true, Value: KnowledgeBaseDialogResult data })
        {
            return;
        }

        var updateResult = await _knowledgeBaseFacade.UpdateAsync(
                originKnowledgeBase.Id,
                data.Name,
                data.Description);
        _session.CheckCurrent();

        var error = updateResult;
        if (updateResult.IsFailure())
        {
            _notices.Publish($"{_localizer["Common:Error"]}: {error.Message}", MoNoticeKind.Error);
            return;
        }

        _notices.Publish(_localizer["Common:Success"], MoNoticeKind.Success);
        await RefreshSelectedKnowledgeBaseAsync();
        _session.CheckCurrent();
    }

    /// <summary>
    /// Opens the markdown document import dialog for the current selection.
    /// </summary>
    public Task ShowDocumentImportDialogAsync()
        => _session.RunAsync(() => ShowDocumentImportDialogAsyncCore(), selectionBound: true);

    private async Task ShowDocumentImportDialogAsyncCore()
    {
        _session.CheckCurrent();
        var originMarkdownGroup = SelectedMarkdownGroup;
        var originKnowledgeBase = SelectedKnowledgeBase;
        if (originKnowledgeBase is null || string.IsNullOrEmpty(originMarkdownGroup))
        {
            return;
        }

        var documentsResult = await _knowledgeDocumentFacade.GetMarkdownDocumentsAsync(originMarkdownGroup);
        _session.CheckCurrent();

        var error = documentsResult.WithoutData();
        var documents = documentsResult.Data;
        if (documentsResult.IsFailure() || documents is null)
        {
            _notices.Publish($"{_localizer["Common:Error"]}: {error.Message}", MoNoticeKind.Error);
            return;
        }

        var existingDocumentIds = DocumentInventory
            .Select(document => document.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var parameters = new Dictionary<string, object?>
        {
            { nameof(DocumentSelectionDialog.AvailableDocuments), documents.ToList() },
            { nameof(DocumentSelectionDialog.ExistingDocumentIds), existingDocumentIds }
        };

        var result = await _session.ShowAsync<DocumentSelectionDialog>(
            _localizer["KnowledgeBase:DocumentImport:Title"],
            parameters,
            new MoDialogOptions { Width = "58rem" });
        _session.CheckCurrent();

        if (result is not { Accepted: true, Value: List<string> selectedDocumentIds })
        {
            return;
        }

        var importResultEnvelope = await _knowledgeDocumentFacade.ImportMarkdownDocumentsAsync(
                originKnowledgeBase.Id,
                originMarkdownGroup,
                selectedDocumentIds);
        _session.CheckCurrent();

        var addError = importResultEnvelope.WithoutData();
        var importResult = importResultEnvelope.Data;
        if (importResultEnvelope.IsFailure() || importResult is null)
        {
            _notices.Publish($"{_localizer["Common:Error"]}: {addError.Message}", MoNoticeKind.Error);
            return;
        }

        _notices.Publish(
            _localizer["KnowledgeBase:DocumentImport:Imported", importResult.AddedCount, importResult.SkippedCount],
            MoNoticeKind.Success);
        await LoadDocumentInventoryAsync();
        _session.CheckCurrent();
    }

    /// <summary>
    /// Uploads Markdown or plain text up to 10 MiB as pending inventory. Indexing requires a matching chunker.
    /// </summary>
    public Task UploadFileAsync(IBrowserFile file)
        => _session.RunAsync(() => UploadFileAsyncCore(file), selectionBound: true);

    private async Task UploadFileAsyncCore(IBrowserFile file)
    {
        _session.CheckCurrent();
        var originKnowledgeBase = SelectedKnowledgeBase;
        if (originKnowledgeBase is null)
        {
            return;
        }

        try
        {
            if (file.Size > KnowledgeSourceFile.MaxBytes)
            {
                _notices.Publish(_localizer["RAG:Indexing:FileTooLarge"], MoNoticeKind.Error);
                return;
            }

            var content = await KnowledgeSourceFile.ReadTextAsync(file, _session.Token);
            _session.CheckCurrent();
            if (content is null)
            {
                _notices.Publish(_localizer["KnowledgeRetrieval:uploadUnsupported"], MoNoticeKind.Error);
                return;
            }

            var uploadResult = await _knowledgeDocumentFacade.UploadDocumentAsync(
                    originKnowledgeBase.Id,
                    file.Name,
                    content);
            _session.CheckCurrent();

            var error = uploadResult;
            if (uploadResult.IsFailure())
            {
                _notices.Publish($"{_localizer["Common:Error"]}: {error.Message}", MoNoticeKind.Error);
                return;
            }

            _notices.Publish(_localizer["Common:Success"], MoNoticeKind.Success);
            await LoadDocumentInventoryAsync();
            _session.CheckCurrent();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _notices.Publish($"{_localizer["Common:Error"]}: {ex.Message}", MoNoticeKind.Error);
        }
    }

    /// <summary>
    /// Deletes one document after confirmation.
    /// </summary>
    public Task DeleteDocumentAsync(DocumentQueueItem document)
        => _session.RunAsync(() => DeleteDocumentAsyncCore(document), selectionBound: true);

    private async Task DeleteDocumentAsyncCore(DocumentQueueItem document)
    {
        _session.CheckCurrent();
        var originKnowledgeBase = SelectedKnowledgeBase;
        if (originKnowledgeBase is null || !string.Equals(originKnowledgeBase.Id, document.KnowledgeBaseId, StringComparison.OrdinalIgnoreCase)) return;

        var confirmed = await _session.ConfirmAsync(
            _localizer["Common:Confirm"],
            _localizer["RAG:DocumentQueue:DeleteConfirm", document.Name],
            confirmLabel: _localizer["Common:Delete"]);
        _session.CheckCurrent();

        if (!confirmed)
        {
            return;
        }

        var removeResult = await _knowledgeDocumentFacade.RemoveDocumentAsync(originKnowledgeBase.Id, document.Id);
        _session.CheckCurrent();

        var error = removeResult;
        if (removeResult.IsFailure())
        {
            _notices.Publish($"{_localizer["Common:Error"]}: {error.Message}", MoNoticeKind.Error);
            return;
        }

        _notices.Publish(_localizer["Common:Success"], MoNoticeKind.Success);
        await RefreshSelectedKnowledgeBaseAsync();
        _session.CheckCurrent();
        await LoadDocumentInventoryAsync();
        _session.CheckCurrent();
    }

    /// <summary>
    /// Opens the raw source preview for one knowledge-base document.
    /// </summary>
    public Task ShowDocumentPreviewAsync(DocumentQueueItem document)
        => _session.RunAsync(() => ShowDocumentPreviewAsyncCore(document), selectionBound: true);

    private async Task ShowDocumentPreviewAsyncCore(DocumentQueueItem document)
    {
        _session.CheckCurrent();
        var originKnowledgeBase = SelectedKnowledgeBase;
        if (originKnowledgeBase is null || !string.Equals(originKnowledgeBase.Id, document.KnowledgeBaseId, StringComparison.OrdinalIgnoreCase)) return;

        var result = await _knowledgeDocumentFacade.GetDocumentPreviewAsync(originKnowledgeBase.Id, document.Id);
        _session.CheckCurrent();
        var error = result.WithoutData();
        var preview = result.Data;
        if (result.IsFailure() || preview is null)
        {
            _notices.Publish($"{_localizer["Common:Error"]}: {error.Message}", MoNoticeKind.Error);
            return;
        }

        var parameters = new Dictionary<string, object?>
        {
            { nameof(KnowledgeBaseDocumentPreviewDialog.DocumentName), preview.DocumentName },
            { nameof(KnowledgeBaseDocumentPreviewDialog.DocumentPath), preview.DocumentId },
            { nameof(KnowledgeBaseDocumentPreviewDialog.Content), preview.Content },
            { nameof(KnowledgeBaseDocumentPreviewDialog.SourceKind), preview.SourceKind },
            { nameof(KnowledgeBaseDocumentPreviewDialog.SourceGroupKey), preview.SourceGroupKey }
        };

        await _session.ShowAsync<KnowledgeBaseDocumentPreviewDialog>(
            _localizer["KnowledgeBase:Documents:Preview:Title"],
            parameters,
            new MoDialogOptions { Width = "76rem" });
        _session.CheckCurrent();
    }

    /// <summary>
    /// Clears all documents after confirmation.
    /// </summary>
    public Task ClearKnowledgeBaseDocumentsAsync()
        => _session.RunAsync(() => ClearKnowledgeBaseDocumentsAsyncCore(), selectionBound: true);

    private async Task ClearKnowledgeBaseDocumentsAsyncCore()
    {
        _session.CheckCurrent();
        var originKnowledgeBase = SelectedKnowledgeBase;
        if (originKnowledgeBase is null)
        {
            return;
        }

        var confirmed = await _session.ConfirmAsync(
            _localizer["Common:Confirm"],
            _localizer["RAG:DocumentQueue:ClearDocumentsConfirm", originKnowledgeBase.Name],
            confirmLabel: _localizer["RAG:DocumentQueue:Actions:ClearDocuments"]);
        _session.CheckCurrent();

        if (!confirmed)
        {
            return;
        }

        var result = await _knowledgeDocumentFacade.ClearDocumentsAsync(originKnowledgeBase.Id);
        _session.CheckCurrent();
        var error = result.WithoutData();
        var removedCount = result.Data;
        if (result.IsFailure())
        {
            _notices.Publish($"{_localizer["Common:Error"]}: {error.Message}", MoNoticeKind.Error);
            return;
        }

        _notices.Publish(_localizer["RAG:DocumentQueue:Messages:DocumentsCleared", removedCount], MoNoticeKind.Success);
        await RefreshSelectedKnowledgeBaseAsync();
        _session.CheckCurrent();
        await LoadDocumentInventoryAsync();
        _session.CheckCurrent();
    }

    /// <summary>
    /// Shows the full indexing error for one document.
    /// </summary>
    public Task ShowIndexingErrorAsync(DocumentQueueItem document)
        => _session.RunAsync(() => ShowIndexingErrorAsyncCore(document), selectionBound: true);

    private async Task ShowIndexingErrorAsyncCore(DocumentQueueItem document)
    {
        _session.CheckCurrent();
        var message = string.IsNullOrWhiteSpace(document.ErrorMessage)
            ? _localizer["Common:Error"].Value
            : document.ErrorMessage;

        await _session.ShowErrorAsync(
            _localizer["Common:Error"],
            $"{document.Name}\n\n{message}");
        _session.CheckCurrent();
    }

}
