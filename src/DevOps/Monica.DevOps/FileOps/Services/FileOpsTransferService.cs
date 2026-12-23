using Monica.Core.Diagnostics;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Logging;
using Monica.DevOps.FileOps.Abstractions;
using Monica.DevOps.FileOps.Exceptions;
using Monica.DevOps.FileOps.Models;
using Monica.DevOps.FileOps.Services.Support;

namespace Monica.DevOps.FileOps.Services;

public class FileOpsTransferService(
    IFileOpsRuntimeConfigStore runtimeConfigStore,
    FileOpsPathPolicy pathPolicy,
    ILogger<FileOpsTransferService> logger) : IFileOpsTransferService
{
    private static readonly FileExtensionContentTypeProvider ContentTypeProvider = new();

    /// <summary>Uploads a file after checking the parent and target against the current runtime write policy.</summary>
    /// <remarks>The caller owns <paramref name="content"/>. Overwrite replaces an existing writable file;
    /// cancellation or copy failure can leave partial output. Returned metadata is sampled after the
    /// destination stream closes. The size limit applies to the supplied <paramref name="contentLength"/>.</remarks>
    public async Task<FileOpsEntrySummary> SaveUploadAsync(
        string directoryPath,
        string fileName,
        long contentLength,
        Stream content,
        bool overwrite,
        CancellationToken cancellationToken = default)
    {
        var runtimeConfig = runtimeConfigStore.GetCurrent();
        if (contentLength > runtimeConfig.MaxUploadFileSizeBytes)
        {
            throw FileOpsOperationException.UploadTooLarge(fileName, DiagnosticFormatter.FormatByteSize(runtimeConfig.MaxUploadFileSizeBytes));
        }

        var targetPath = pathPolicy.ResolveChildPath(runtimeConfig, directoryPath, fileName);
        if ((File.Exists(targetPath) || Directory.Exists(targetPath)) && !overwrite)
        {
            throw FileOpsOperationException.EntryAlreadyExists(targetPath);
        }

        pathPolicy.EnsureEntryWritable(runtimeConfig, targetPath);
        var fileMode = overwrite ? FileMode.Create : FileMode.CreateNew;
        await using (var targetStream = new FileStream(targetPath, fileMode, FileAccess.Write, FileShare.None))
        {
            await content.CopyToAsync(targetStream, cancellationToken);
        }

        var fileInfo = new FileInfo(targetPath);
        logger.LogInformation("Uploaded FileOps file to {Path}", targetPath);
        return new FileOpsEntrySummary
        {
            Name = fileInfo.Name,
            FullPath = fileInfo.FullName,
            Kind = FileOpsEntryKind.File,
            Extension = fileInfo.Extension,
            SizeBytes = fileInfo.Length,
            LastModifiedAt = fileInfo.LastWriteTimeUtc,
            IsReadOnly = pathPolicy.IsReadOnlyPath(runtimeConfig, fileInfo.FullName),
            CanDownload = fileInfo.Length <= runtimeConfig.MaxDownloadFileSizeBytes,
            CanEditText = fileInfo.Length <= runtimeConfig.MaxTextFileSizeBytes &&
                          runtimeConfig.CanEditExtension(fileInfo.Extension) &&
                          runtimeConfig.AllowWriteOperations &&
                          !pathPolicy.IsReadOnlyPath(runtimeConfig, fileInfo.FullName)
        };
    }

    /// <inheritdoc />
    public Task<FileOpsDownloadDescriptor> OpenDownloadAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var runtimeConfig = runtimeConfigStore.GetCurrent();
        var file = pathPolicy.ResolveFile(runtimeConfig, path);
        var fileInfo = new FileInfo(file.FullPath);
        if (fileInfo.Length > runtimeConfig.MaxDownloadFileSizeBytes)
        {
            throw FileOpsOperationException.DownloadTooLarge(file.FullPath, DiagnosticFormatter.FormatByteSize(runtimeConfig.MaxDownloadFileSizeBytes));
        }

        if (!ContentTypeProvider.TryGetContentType(fileInfo.Name, out var contentType))
        {
            contentType = "application/octet-stream";
        }

        var stream = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Task.FromResult(new FileOpsDownloadDescriptor
        {
            FullPath = file.FullPath,
            FileName = fileInfo.Name,
            ContentType = contentType,
            SizeBytes = fileInfo.Length,
            LastModifiedAt = fileInfo.LastWriteTimeUtc,
            ContentStream = stream
        });
    }
}
