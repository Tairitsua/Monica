using System.Text;
using Monica.Core.Results;
using Monica.DevOps.FileOps.Exceptions;
using Monica.DevOps.FileOps.Models;
using Test.Monica.DevOps.FileOps.Support;
using Xunit;

namespace Test.Monica.DevOps.FileOps.Services;

public sealed class FileOpsResourceOwnershipTests
{
    [Fact]
    public async Task OpenDownloadAsync_WhenCallerDisposesDescriptorStream_ShouldReleaseFileWithoutDeletingSource()
    {
        using var fixture = new FileOpsFilesystemFixture();
        var source = Path.Combine(fixture.Root, "harmless-download.txt");
        var expected = Encoding.UTF8.GetBytes("Harmless real file bytes.");
        await File.WriteAllBytesAsync(source, expected, TestContext.Current.CancellationToken);

        var result = await fixture.Facade.OpenDownloadAsync(source, TestContext.Current.CancellationToken);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Null(result.Message);
        var descriptor = Assert.IsType<FileOpsDownloadDescriptor>(result.Data);
        try
        {
            Assert.Equal(source, descriptor.FullPath);
            Assert.Equal("harmless-download.txt", descriptor.FileName);
            Assert.Equal(expected.LongLength, descriptor.SizeBytes);
            Assert.True(descriptor.ContentStream.CanRead);
            await using var copied = new MemoryStream();
            await descriptor.ContentStream.CopyToAsync(copied, TestContext.Current.CancellationToken);
            Assert.Equal(expected, copied.ToArray());
        }
        finally { await descriptor.ContentStream.DisposeAsync(); }

        Assert.False(descriptor.ContentStream.CanRead);
        Assert.True(File.Exists(source));
        await using var exclusive = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(expected.LongLength, exclusive.Length);
    }

    [Fact]
    public async Task OpenDownloadAsync_WhenDirectoryIsRequested_ShouldRejectItWithoutReturningAStream()
    {
        using var fixture = new FileOpsFilesystemFixture();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "child.txt"), "child", token);

        var result = await fixture.Facade.OpenDownloadAsync(fixture.Root, token);

        Assert.Equal(ResultStatus.BadRequest, result.Status);
        Assert.Null(result.Data);
        Assert.Contains("GeneratedMessages:FileExpected", result.Message);
    }

    [Fact]
    public async Task OpenDownloadAsync_WhenFileExceedsHostLimit_ShouldRejectIt()
    {
        using var fixture = new FileOpsFilesystemFixture();
        var token = TestContext.Current.CancellationToken;
        fixture.Configure(config => config.MaxUploadFileSizeBytes = config.MaxDownloadFileSizeBytes = 64 * 1024);
        var path = Path.Combine(fixture.Root, "large.bin");
        await File.WriteAllBytesAsync(path, new byte[64 * 1024 + 1], token);

        var error = await Assert.ThrowsAsync<FileOpsOperationException>(() => fixture.Transfer.OpenDownloadAsync(path, token));

        Assert.Equal(FileOpsMessageCode.DownloadTooLarge, error.MessageCode);
    }
}
