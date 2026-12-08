using System.Text;
using System.Text.Json;

namespace Monica.AI.Storage.Providers;

/// <summary>Publishes complete files by replacing them within their parent directory.</summary>
internal static class AtomicFileStorage
{
    public static FileStream? OpenReadOrNull(string fullPath)
    {
        try
        {
            return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    public static Task WriteUtf8TextAsync(string fullPath, string content, CancellationToken ct)
        => WriteAsync(fullPath, async stream =>
        {
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            await writer.WriteAsync(content.AsMemory(), ct);
        }, flushToDisk: false, ct);

    public static Task WriteJsonAsync<T>(string fullPath, T value, JsonSerializerOptions options, bool flushToDisk,
        CancellationToken ct)
        => WriteAsync(fullPath, stream => JsonSerializer.SerializeAsync(stream, value, options, ct), flushToDisk, ct);

    private static async Task WriteAsync(string fullPath, Func<FileStream, Task> write, bool flushToDisk,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temporaryPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = FileOptions.Asynchronous | (flushToDisk ? FileOptions.WriteThrough : FileOptions.None);
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 65536, options))
            {
                await write(stream);
                if (flushToDisk)
                {
                    await stream.FlushAsync(ct);
                    stream.Flush(flushToDisk: true);
                }
            }

            ct.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
