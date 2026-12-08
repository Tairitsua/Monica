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

    /// <summary>Coordinates read-modify-write operations across processes using a persistent lock file.</summary>
    public static async Task<T> WithLockAsync<T>(
        string lockFilePath,
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(lockFilePath)!);
        var deadline = Environment.TickCount64 + 30000;
        FileStream lease;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                lease = new FileStream(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                break;
            }
            catch (IOException ex) when (Environment.TickCount64 < deadline && IsSharingViolation(ex))
            {
                await Task.Delay(25, ct);
            }
        }

        // Releasing the handle, not deleting the lock file, preserves one lock identity across writers.
        await using (lease)
        {
            return await action(ct);
        }
    }

    private static bool IsSharingViolation(IOException exception)
        // Linux EAGAIN, Windows sharing/lock violations, and macOS EWOULDBLOCK.
        => (exception.HResult & 0xFFFF) is 11 or 32 or 33 or 35;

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
