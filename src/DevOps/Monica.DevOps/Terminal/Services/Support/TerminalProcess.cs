using System.Diagnostics;
using System.Text;
using Monica.DevOps.Terminal.Models;

namespace Monica.DevOps.Terminal.Services.Support;

internal interface ITerminalProcessFactory
{
    ITerminalProcess Create(ProcessStartInfo startInfo);
}

internal interface ITerminalProcess : IDisposable
{
    event Action<string, string?>? OutputReceived;
    bool Start();
    void BeginOutputRead(Action<Exception> failed);
    /// <summary>Waits for process exit and both readers to finish. Cancellation interrupts each wait.</summary>
    Task WaitForExitAsync(CancellationToken ct);
    bool HasExited { get; }
    int ExitCode { get; }
    void KillProcessTree();
}

internal sealed class SystemTerminalProcessFactory : ITerminalProcessFactory
{
    public ITerminalProcess Create(ProcessStartInfo startInfo) => new SystemTerminalProcess(startInfo);
}

internal sealed class SystemTerminalProcess : ITerminalProcess
{
    private readonly Process _process;
    private StreamReader? _stdout, _stderr;
    private Task _readers = Task.CompletedTask;
    public SystemTerminalProcess(ProcessStartInfo startInfo) => _process = new Process { StartInfo = startInfo };
    public event Action<string, string?>? OutputReceived;
    public bool HasExited => _process.HasExited;
    public int ExitCode => _process.ExitCode;
    public bool Start() => _process.Start();
    public void BeginOutputRead(Action<Exception> failed)
    {
        _readers = Task.WhenAll(
            PumpAsync(_stdout = _process.StandardOutput, TerminalOutputStreams.Stdout),
            PumpAsync(_stderr = _process.StandardError, TerminalOutputStreams.Stderr));

        async Task PumpAsync(StreamReader reader, string stream)
        {
            // Start both pumps and the timeout wait even if a busy pipe always completes reads inline.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            try { await ReadLinesAsync(reader, line => OutputReceived?.Invoke(stream, line)).ConfigureAwait(false); }
            catch (Exception error) { failed(error); }
        }
    }

    // Process.BeginOutputReadLine can accumulate an entire unterminated line before its first callback.
    internal static async Task ReadLinesAsync(TextReader reader, Action<string> emit)
    {
        const int MAX_LINE_CHARS = 256 * 1024;
        var buffer = new char[4096];
        var line = new StringBuilder();
        var afterCr = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
        {
            for (var i = 0; i < count; i++)
            {
                var ch = buffer[i];
                var skip = afterCr && ch == '\n';
                afterCr = ch == '\r';
                if (skip) continue;
                if (ch is '\r' or '\n')
                {
                    emit(line.ToString());
                    line.Clear();
                    continue;
                }
                if (line.Length == MAX_LINE_CHARS)
                    throw new InvalidDataException("Terminal output line exceeds 262144 UTF-16 characters.");
                line.Append(ch);
            }
        }
        if (line.Length > 0) emit(line.ToString());
    }

    public async Task WaitForExitAsync(CancellationToken ct)
    {
        await _process.WaitForExitAsync(ct).ConfigureAwait(false);
        await _readers.WaitAsync(ct).ConfigureAwait(false);
    }
    public void KillProcessTree() => _process.Kill(entireProcessTree: true);
    public void Dispose()
    {
        _stdout?.Dispose();
        _stderr?.Dispose();
        _process.Dispose();
    }
}
