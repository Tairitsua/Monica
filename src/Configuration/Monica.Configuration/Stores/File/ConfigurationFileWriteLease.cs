namespace Monica.Configuration.Stores.File;

internal static class ConfigurationFileWriteLease
{
    internal const string FileName = ".writer.lock";

    internal static Task<FileStream> AcquireAsync(string rootDirectory, CancellationToken cancellationToken) =>
        AcquireFileAsync(Path.Combine(rootDirectory, FileName), cancellationToken);

    internal static async Task<FileStream> AcquireFileAsync(string lockPath, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException exception) when (IsContention(exception))
            {
                await Task.Delay(50, cancellationToken);
            }
        }
    }

    private static bool IsContention(IOException exception)
    {
        var code = exception.HResult & 0xffff;
        return OperatingSystem.IsWindows() ? code is 32 or 33 : code is 11 or 35;
    }

    internal static async Task ReplaceAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await System.IO.File.WriteAllBytesAsync(temp, bytes, cancellationToken);
            System.IO.File.Move(temp, path, overwrite: true);
        }
        finally { System.IO.File.Delete(temp); }
    }
}
