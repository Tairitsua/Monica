using System.Text.Json;
using AwesomeAssertions;
using Monica.AI.Storage.Providers;

namespace Test.Monica.AI.Storage.Providers;

public sealed class AtomicFileStorageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("monica-atomic-").FullName;

    [Fact]
    public void OpenReadOrNull_WhenFileOrDirectoryIsMissing_ShouldReturnNull()
    {
        AtomicFileStorage.OpenReadOrNull(Path.Combine(_root, "absent.txt")).Should().BeNull();
        AtomicFileStorage.OpenReadOrNull(Path.Combine(_root, "absent", "note.txt")).Should().BeNull();
    }

    [Fact]
    public void OpenReadOrNull_WhenPathIsNotAReadableFile_ShouldPropagateFailure()
    {
        var failure = Record.Exception(() => AtomicFileStorage.OpenReadOrNull(_root)?.Dispose());

        (failure is IOException or UnauthorizedAccessException).Should().BeTrue();
    }

    [Fact]
    public async Task WriteJsonAsync_WhenSerializationFails_ShouldPreservePublishedFileAndRemoveTemp()
    {
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(_root, "state.json");
        var options = new JsonSerializerOptions { WriteIndented = true };
        await AtomicFileStorage.WriteJsonAsync(path, new { Value = "Original" }, options, flushToDisk: true, ct);
        var before = File.ReadAllBytes(path);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AtomicFileStorage.WriteJsonAsync(path, new UnserializableDocument(), options, flushToDisk: true, ct));

        File.ReadAllBytes(path).Should().Equal(before);
        Directory.GetFiles(_root).Should().Equal(path);
    }

    [Fact]
    public async Task WriteJsonAsync_WhenCancelledDuringSerialization_ShouldNotPublishNewFile()
    {
        var path = Path.Combine(_root, "state.json");
        var options = new JsonSerializerOptions();
        await AtomicFileStorage.WriteJsonAsync(path, new { Value = "Original" }, options, flushToDisk: true,
            TestContext.Current.CancellationToken);
        var before = File.ReadAllBytes(path);
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AtomicFileStorage.WriteJsonAsync(path, new CancelledDocument(cancellation), options,
                flushToDisk: true, cancellation.Token));

        File.ReadAllBytes(path).Should().Equal(before);
        Directory.GetFiles(_root).Should().Equal(path);
    }

    [Fact]
    public async Task WriteJsonAsync_WhenTempCleanupAlsoFails_ShouldPreservePrimaryFailure()
    {
        var path = Path.Combine(_root, "state.json");
        var ct = TestContext.Current.CancellationToken;
        await AtomicFileStorage.WriteJsonAsync(path, new { Value = "Original" }, new(), flushToDisk: true, ct);
        var before = File.ReadAllBytes(path);
        string? temporary = null;
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                AtomicFileStorage.WriteJsonAsync(path, new FailingDocument(() =>
                {
                    temporary = Directory.GetFiles(_root, "*.tmp").Single();
                    if (OperatingSystem.IsWindows())
                        File.SetAttributes(temporary, FileAttributes.ReadOnly);
                    else
                    {
                        File.Move(temporary, temporary + ".retired");
                        Directory.CreateDirectory(temporary);
                    }
                }), new(), flushToDisk: true, ct));
            error.Message.Should().Be("Primary serialization failure.");
            File.ReadAllBytes(path).Should().Equal(before);
            temporary.Should().NotBeNull();
            (File.Exists(temporary) || Directory.Exists(temporary)).Should().BeTrue();
        }
        finally
        {
            if (OperatingSystem.IsWindows() && temporary is not null && File.Exists(temporary))
                File.SetAttributes(temporary, FileAttributes.Normal);
        }
    }

    private sealed class FailingDocument(Action obstructCleanup)
    {
        public string Value
        {
            get
            {
                obstructCleanup();
                throw new InvalidOperationException("Primary serialization failure.");
            }
        }
    }

    private sealed class UnserializableDocument
    {
        public string Value => throw new InvalidOperationException("Serialization interrupted.");
    }

    private sealed class CancelledDocument(CancellationTokenSource cancellation)
    {
        public string Value
        {
            get
            {
                cancellation.Cancel();
                return "Replacement";
            }
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
