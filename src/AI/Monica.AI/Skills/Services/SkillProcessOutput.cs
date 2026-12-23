using System.Diagnostics;
using System.Text;

namespace Monica.AI.Skills.Services;

/// <summary>Collects complete tool output or fails. A partial search or truncated script result is not usable.</summary>
internal static class SkillProcessOutput
{
    internal const int MAX_CHARS_PER_STREAM = 2 * 1024 * 1024;

    internal static async Task<(string Output, string Error, int ExitCode)> RunAsync(ProcessStartInfo startInfo,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start '{startInfo.FileName}'.");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var registration = lifetime.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            catch (System.ComponentModel.Win32Exception) { /* Keep the original timeout or output failure. */ }
        });
        var output = ReadAsync(process.StandardOutput, "stdout");
        var error = ReadAsync(process.StandardError, "stderr");
        try
        {
            await Task.WhenAll(output, error, process.WaitForExitAsync(lifetime.Token)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return (await output, await error, process.ExitCode);
        }
        finally
        {
            if (lifetime.IsCancellationRequested)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await process.WaitForExitAsync(cleanup.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cleanup.IsCancellationRequested)
                {
                    throw new TimeoutException("Skill process did not exit within five seconds of termination.");
                }
            }
        }

        async Task<string> ReadAsync(StreamReader reader, string stream)
        {
            try { return await ReadBoundedAsync(reader, stream, lifetime.Token).ConfigureAwait(false); }
            catch
            {
                // An unread full pipe can prevent the writer from exiting and the other stream from closing.
                await lifetime.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    internal static async Task<string> ReadBoundedAsync(TextReader reader, string stream, CancellationToken ct)
    {
        var buffer = new char[8192];
        var text = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            if (count > MAX_CHARS_PER_STREAM - text.Length)
                throw new InvalidDataException($"Skill process {stream} exceeded the 4 MiB UTF-16 limit. Narrow the request.");
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }
}
