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
