using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Monica.DevOps.FileOps.Abstractions;
using Monica.DevOps.FileOps.Exceptions;
using Monica.DevOps.Localization;
using Monica.DevOps.FileOps.Models;
using Monica.DevOps.FileOps.Services.Support;
using Monica.Core.Results;

namespace Monica.DevOps.FileOps.Facades;

/// <summary>Projects the scoped FileOps filesystem and transfer boundaries into result envelopes.</summary>
/// <remarks>Injected services are borrowed. Callers own upload input streams and successful download streams.
/// Service failures are returned as failed envelopes; cancellation propagates. A failed or canceled mutation can
/// already have applied filesystem changes. Native UI retirement must therefore observe actual producer completion.</remarks>
public class FileOpsFacade(
    IPermissionAuthorizer authorizer,
    IFileOpsWorkspaceService workspaceService,
    IFileOpsTransferService transferService,
    FileOpsMessageLocalizer messageLocalizer,
    IStringLocalizer<FileOpsResource> localizer,
    ILogger<FileOpsFacade> logger)
{
    public async Task<Result<FileOpsRuntimeConfig>> GetRuntimeConfigAsync(CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<FileOpsRuntimeConfig>();

        return await ExecuteAsync(
            () => workspaceService.GetRuntimeConfigAsync(cancellationToken),
            ex => localizer["ServiceMessages:LoadRuntimeConfigFailed", messageLocalizer.TranslateExceptionMessage(ex)].Value,
            "Failed to load FileOps runtime configuration.");
    }

    public async Task<Result> SaveRuntimeConfigAsync(FileOpsRuntimeConfig runtimeConfig, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.ManagePolicy, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();

        var normalizedConfig = runtimeConfig.Clone().Normalize();
        return await ExecuteAsync(
            () => workspaceService.UpdateRuntimeConfigAsync(normalizedConfig, cancellationToken),
            () => messageLocalizer.GetRuntimeConfigSavedMessage(normalizedConfig),
            ex => localizer["ServiceMessages:SaveRuntimeConfigFailed", messageLocalizer.TranslateExceptionMessage(ex)].Value,
            "Failed to save FileOps runtime configuration.");
    }

    public async Task<Result<FileOpsBrowseResult>> BrowseAsync(string? path, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<FileOpsBrowseResult>();

        return await ExecuteAsync(
            () => workspaceService.BrowseAsync(path, cancellationToken),
            ex => localizer["ServiceMessages:BrowseFailed", path ?? string.Empty, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to browse FileOps path {path ?? "(default)"}.");
    }

    /// <summary>Projects a current metadata observation for one exact file under the existing policy.</summary>
    public async Task<Result<FileOpsEntrySummary>> ObserveFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<FileOpsEntrySummary>();

        return await ExecuteAsync(
            () => workspaceService.ObserveFileAsync(path, cancellationToken),
            ex => localizer["ServiceMessages:ObserveFileFailed", path, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to observe FileOps file {path}.");
    }

    public async Task<Result<FileOpsFileTextContent>> ReadTextFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<FileOpsFileTextContent>();

        return await ExecuteAsync(
            () => workspaceService.ReadTextFileAsync(path, cancellationToken),
            ex => localizer["ServiceMessages:ReadTextFailed", path, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to read FileOps text file {path}.");
    }

    public async Task<Result> SaveTextFileAsync(FileOpsTextUpdateRequest request, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.Write, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await ExecuteAsync(
            () => workspaceService.SaveTextFileAsync(request, cancellationToken),
            () => messageLocalizer.GetTextFileSavedMessage(request.Path),
            ex => localizer["ServiceMessages:SaveTextFailed", request.Path, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to save FileOps text file {request.Path}.");
    }

    public async Task<Result> CreateDirectoryAsync(FileOpsCreateDirectoryRequest request, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.Write, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await ExecuteAsync(
            async () =>
            {
                var createdPath = await workspaceService.CreateDirectoryAsync(request, cancellationToken);
                return messageLocalizer.GetDirectoryCreatedMessage(createdPath);
            },
            ex => localizer["ServiceMessages:CreateDirectoryFailed", request.ParentPath, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to create FileOps directory in {request.ParentPath}.");
    }

    public async Task<Result> DeleteEntryAsync(FileOpsDeleteRequest request, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.Delete, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await ExecuteAsync(
            async () =>
            {
                var result = await workspaceService.DeleteEntryAsync(request, cancellationToken);
                return messageLocalizer.GetEntryDeletedMessage(result);
            },
            ex => localizer["ServiceMessages:DeleteEntryFailed", request.Path, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to delete FileOps entry {request.Path}.");
    }

    public async Task<Result<FileOpsDownloadDescriptor>> OpenDownloadAsync(string path, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.Download, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<FileOpsDownloadDescriptor>();

        return await ExecuteAsync(
            () => transferService.OpenDownloadAsync(path, cancellationToken),
            ex => localizer["ServiceMessages:DownloadFailed", path, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to open FileOps download stream for {path}.");
    }

    public async Task<Result<FileOpsDownloadDescriptor>> OpenArchiveDownloadAsync(
        FileOpsArchiveDownloadRequest request,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.Download, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<FileOpsDownloadDescriptor>();

        return await ExecuteAsync(
            () => transferService.OpenArchiveDownloadAsync(request, cancellationToken),
            ex => localizer["ServiceMessages:ArchiveDownloadFailed", messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to open FileOps archive download stream for {request.Paths?.Count ?? 0} entries.");
    }

    public async Task<Result<FileOpsBatchDeleteResult>> DeleteEntriesAsync(
        FileOpsBatchDeleteRequest request,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.Delete, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<FileOpsBatchDeleteResult>();

        return await ExecuteAsync(
            () => workspaceService.DeleteEntriesAsync(request, cancellationToken),
            ex => localizer["ServiceMessages:BatchDeleteFailed", messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to batch delete {request.Paths.Count} FileOps entries.");
    }

    public async Task<Result<FileOpsUploadResult>> UploadAsync(
        string directoryPath,
        IReadOnlyCollection<FileOpsUploadPayload> files,
        bool overwrite = true,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(FileOpsPermissions.Write, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<FileOpsUploadResult>();

        return await ExecuteAsync(
            async () =>
            {
                if (files.Count == 0)
                {
                    throw FileOpsOperationException.UploadFilesRequired();
                }

                var uploadedEntries = new List<FileOpsEntrySummary>(files.Count);
                foreach (var file in files)
                {
                    uploadedEntries.Add(await transferService.SaveUploadAsync(
                        directoryPath,
                        file.FileName,
                        file.Length,
                        file.Content,
                        overwrite,
                        cancellationToken));
                }

                return new FileOpsUploadResult
                {
                    DirectoryPath = directoryPath,
                    Overwrite = overwrite,
                    UploadedEntries = uploadedEntries
                };
            },
            ex => localizer["ServiceMessages:UploadFailed", directoryPath, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to upload FileOps files into {directoryPath}.");
    }

    private async Task<Result<T>> ExecuteAsync<T>(
        Func<Task<T>> action,
        Func<Exception, string> failureMessageFactory,
        string logMessage)
    {
        try
        {
            return Result.Success(await action());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "{LogMessage}", logMessage);
            return Result.Failure<T>(ex is FileOpsOperationException ? failureMessageFactory(ex) : localizer["ServiceMessages:OperationFailed"].Value, GetResultStatus(ex));
        }
    }

    private async Task<Result> ExecuteAsync(
        Func<Task> action,
        Func<string> successMessageFactory,
        Func<Exception, string> failureMessageFactory,
        string logMessage)
    {
        try
        {
            await action();
            return Result.Success().WithMessage(successMessageFactory());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "{LogMessage}", logMessage);
            return Result.Failure(ex is FileOpsOperationException ? failureMessageFactory(ex) : localizer["ServiceMessages:OperationFailed"].Value, GetResultStatus(ex));
        }
    }

    private async Task<Result> ExecuteAsync(
        Func<Task<string>> action,
        Func<Exception, string> failureMessageFactory,
        string logMessage)
    {
        try
        {
            return Result.Success().WithMessage(await action());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "{LogMessage}", logMessage);
            return Result.Failure(ex is FileOpsOperationException ? failureMessageFactory(ex) : localizer["ServiceMessages:OperationFailed"].Value, GetResultStatus(ex));
        }
    }

    private static ResultStatus GetResultStatus(Exception exception)
    {
        return exception switch
        {
            ArgumentException => ResultStatus.BadRequest,
            InvalidOperationException => ResultStatus.BadRequest,
            KeyNotFoundException => ResultStatus.BadRequest,
            DirectoryNotFoundException => ResultStatus.BadRequest,
            FileNotFoundException => ResultStatus.BadRequest,
            IOException => ResultStatus.BadRequest,
            UnauthorizedAccessException => ResultStatus.Forbidden,
            FileOpsOperationException => ResultStatus.BadRequest,
            _ => ResultStatus.InternalError
        };
    }
}
