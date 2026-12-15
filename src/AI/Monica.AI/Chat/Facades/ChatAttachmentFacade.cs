using Monica.Core.Authorization;
using Monica.Modules;
using Monica.AI.Chat.Abstractions;
using Monica.AI.Chat.Models;
using Monica.Core.Results;

namespace Monica.AI.Chat.Facades;

/// <summary>Provides attachment upload, preview, and draft removal for the current trusted partition.</summary>
public sealed class ChatAttachmentFacade(
    IPermissionAuthorizer authorizer,
    IChatAttachmentStore store,
    IChatHistoryPartitionResolver partitions)
{
    /// <summary>
    /// Stores a supported image or document before it is attached to a message. The caller owns the
    /// stream and should dispose it after this method completes. Size and document limits are host-configured.
    /// The conversation must be persisted and active; an upload completing after archival or deletion is rejected.
    /// </summary>
    public async Task<Result<ChatAttachmentReference>> UploadAsync(string sessionId, string fileName,
        string mediaType, Stream content, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<ChatAttachmentReference>();

        try
        {
            return Result.Success(await store.SaveAsync(await partitions.ResolveAsync(ct), sessionId,
                fileName, mediaType, content, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Result.Failure<ChatAttachmentReference>("ChatAttachment operation failed.");
        }
    }

    /// <summary>Reads a conversation attachment for a preview or inspector within the current partition.</summary>
    public async Task<Result<ChatAttachmentData>> ReadAsync(string sessionId, string attachmentId, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<ChatAttachmentData>();

        try
        {
            return Result.Success(await store.ReadAsync(await partitions.ResolveAsync(ct), sessionId, attachmentId, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Result.Failure<ChatAttachmentData>("ChatAttachment operation failed.");
        }
    }

    /// <summary>Removes a staged attachment that has not been committed to a conversation.</summary>
    public async Task<Result> DeleteAsync(string sessionId, string attachmentId, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        try
        {
            await store.DeleteAsync(await partitions.ResolveAsync(ct), sessionId, attachmentId, ct);
            return Result.Success();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Result.Failure("ChatAttachment operation failed.");
        }
    }
}
