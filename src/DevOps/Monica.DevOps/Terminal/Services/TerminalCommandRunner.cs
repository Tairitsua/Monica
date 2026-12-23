using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.DevOps.Terminal.Models;
using Monica.DevOps.Terminal.Services.Support;
using Monica.Modules;

namespace Monica.DevOps.Terminal.Services;

/// <summary>Executes a fresh non-interactive local shell and joins its output observers before returning.</summary>
public sealed class TerminalCommandRunner
{
    private const int CLEANUP_TIMEOUT_SECONDS = 30;
    private readonly TerminalEnvironmentDetector _environmentDetector;
    private readonly ModuleTerminalOption _options;
    private readonly ILogger<TerminalCommandRunner> _logger;
    private readonly ITerminalProcessFactory _processFactory;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the system-process runner; dependencies are borrowed.</summary>
    public TerminalCommandRunner(TerminalEnvironmentDetector environmentDetector,
        IOptions<ModuleTerminalOption> options, ILogger<TerminalCommandRunner> logger)
        : this(environmentDetector, options, logger, new SystemTerminalProcessFactory()) { }

    internal TerminalCommandRunner(TerminalEnvironmentDetector environmentDetector,
        IOptions<ModuleTerminalOption> options, ILogger<TerminalCommandRunner> logger,
        ITerminalProcessFactory processFactory, TimeProvider? timeProvider = null)
    {
        _environmentDetector = environmentDetector;
        _options = options.Value;
        _logger = logger;
        _processFactory = processFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal int ResolveTimeoutSeconds(int? requestedSeconds) =>
        Math.Clamp(requestedSeconds ?? _options.DefaultTimeoutSeconds, 1, _options.MaxTimeoutSeconds);

    /// <summary>Executes one command, preserving plaintext output and observing every callback.</summary>
    /// <remarks>Cancellation or timeout requests process-tree termination. A separate 30-second deadline bounds
    /// the wait for process exit and both output streams to end. Descendants may survive termination.
    /// Output lines over 262144 UTF-16 characters or an observer backlog over 4096 queued frames or 4 MiB
    /// of outstanding UTF-16 payload fail the command and request termination. All accepted callbacks are joined,
    /// so a stalled callback can still prevent completion.</remarks>
    /// <param name="command">Command text.</param>
    /// <param name="workingDirectory">Process starting directory.</param>
    /// <param name="timeoutSeconds">Optional timeout clamped to the configured range.</param>
    /// <param name="outputCallback">Optional serial async observer, invoked outside capture locks.</param>
    /// <param name="ct">Explicit execution cancellation, not a UI visit lifetime.</param>
    /// <returns>The drained result with exit code -1 for cancellation or command timeout.</returns>
    /// <exception cref="InvalidDataException">A line or observer backlog exceeded its limit.</exception>
    /// <exception cref="TimeoutException">The cleanup deadline elapsed before exit and stream completion were confirmed.</exception>
    /// <exception cref="AggregateException">Multiple execution, cleanup or callback failures occurred.</exception>
    public async Task<TerminalCommandResult> ExecuteAsync(string command, string workingDirectory,
        int? timeoutSeconds, Func<TerminalOutputLine, CancellationToken, ValueTask>? outputCallback = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        return await ExecuteWithTimeoutAsync(command, workingDirectory, ResolveTimeoutSeconds(timeoutSeconds),
            outputCallback, ct).ConfigureAwait(false);
    }

    internal async Task<TerminalCommandResult> ExecuteWithTimeoutAsync(string command, string workingDirectory,
        int timeout, Func<TerminalOutputLine, CancellationToken, ValueTask>? outputCallback, CancellationToken ct)
    {
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout), _timeProvider);
        using var executionCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var result = new TerminalCommandResult { Command = command, WorkingDirectory = workingDirectory };
        var startedAt = Stopwatch.GetTimestamp();
        var captureLock = new object();
        var tail = new TerminalOutputBuffer(_options.MaxOutputLines);
        var queue = outputCallback is null ? null : Channel.CreateBounded<TerminalOutputLine>(
            new BoundedChannelOptions(4096) { SingleReader = true, SingleWriter = true });
        var pendingCharacters = 0;
        Exception? captureFailure = null;
        var accepting = true;
        var failures = new List<Exception>();
        using var process = _processFactory.Create(CreateStartInfo(_environmentDetector.Detect(), command, workingDirectory));
        var consumer = queue is null ? null : ConsumeAsync(queue.Reader, outputCallback!);
        process.OutputReceived += Capture;
        var started = false;
        var drained = false;
        try
        {
            _logger.LogInformation("Executing terminal command in {WorkingDirectory}: {Command}", workingDirectory, command);
            started = process.Start();
            if (!started) throw new InvalidOperationException("Failed to start the terminal command process.");
            process.BeginOutputRead(FailCapture);
            await process.WaitForExitAsync(executionCts.Token).ConfigureAwait(false);
            drained = true;
            result.ExitCode = process.ExitCode;
        }
        catch (OperationCanceledException) when (executionCts.IsCancellationRequested)
        {
            result.Canceled = true;
            result.TimedOut = timeoutCts.IsCancellationRequested;
            result.ExitCode = -1;
        }
        catch (Exception exception) { failures.Add(exception); }
        finally
        {
            if (started && !drained)
            {
                try { if (!process.HasExited) process.KillProcessTree(); }
                catch (InvalidOperationException exception)
                {
                    try { if (!process.HasExited) failures.Add(exception); }
                    catch (Exception stateFailure) { failures.Add(exception); failures.Add(stateFailure); }
                }
                catch (Exception exception) { failures.Add(exception); }
                // A descendant can keep redirected streams open after the shell exits.
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(CLEANUP_TIMEOUT_SECONDS), _timeProvider);
                try { await process.WaitForExitAsync(cleanup.Token).ConfigureAwait(false); }
                catch (OperationCanceledException exception) when (cleanup.IsCancellationRequested)
                {
                    failures.Add(new TimeoutException(
                        $"Terminal cleanup timed out after {CLEANUP_TIMEOUT_SECONDS} seconds waiting for process exit " +
                        "and both output streams to end. A process may still be running.",
                        exception));
                }
                catch (Exception exception) { failures.Add(exception); }
            }
            if (result.Canceled)
                CaptureLine(TerminalOutputStreams.System,
                    result.TimedOut ? $"Command timed out after {timeout} second(s)." : "Command canceled.",
                    result.TimedOut ? new(TerminalOutputNoticeKind.TimedOut, Count: timeout) : new(TerminalOutputNoticeKind.Canceled));
            lock (captureLock)
            {
                accepting = false;
                queue?.Writer.TryComplete();
                if (captureFailure is not null) failures.Add(captureFailure);
            }
            process.OutputReceived -= Capture;
            var observerFailure = consumer is null ? null : await consumer.ConfigureAwait(false);
            if (observerFailure is not null) failures.Add(observerFailure);
            result.Duration = Stopwatch.GetElapsedTime(startedAt);
            result.Output.AddRange(tail.Snapshot(TerminalOutputNoticeKind.ResultTruncated));
        }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Terminal execution or drainage failed.", failures);
        return result;

        void Capture(string stream, string? text)
        {
            if (text is not null) CaptureLine(stream, text);
        }

        void FailCapture(Exception error)
        {
            lock (captureLock)
            {
                if (!accepting) return;
                accepting = false;
                captureFailure = error;
                executionCts.Cancel();
            }
        }

        void CaptureLine(string stream, string text, TerminalOutputNotice? notice = null)
        {
            lock (captureLock)
            {
                if (!accepting) return;
                var line = new TerminalOutputLine { Stream = stream, Text = text, Notice = notice };
                if (queue is not null)
                {
                    if (pendingCharacters + text.Length > TerminalOutputBuffer.MAX_TEXT_CHARS ||
                        !queue.Writer.TryWrite(line))
                    {
                        FailCapture(new InvalidDataException("Terminal output exceeded the pending observer budget."));
                        return;
                    }
                    pendingCharacters += text.Length;
                }
                tail.Add(line);
            }
        }

        async Task<Exception?> ConsumeAsync(ChannelReader<TerminalOutputLine> reader,
            Func<TerminalOutputLine, CancellationToken, ValueTask> observe)
        {
            Exception? failure = null;
            await foreach (var line in reader.ReadAllAsync().ConfigureAwait(false))
            {
                try { await observe(line, ct).ConfigureAwait(false); }
                catch (OperationCanceledException exception) when (ct.IsCancellationRequested && exception.CancellationToken == ct) { }
                catch (Exception exception) { failure ??= exception; }
                finally { lock (captureLock) pendingCharacters -= line.Text.Length; }
            }
            return failure;
        }
    }

    private static ProcessStartInfo CreateStartInfo(TerminalEnvironmentInfo environment, string command, string directory)
    {
        var info = new ProcessStartInfo { FileName = environment.ShellPath, WorkingDirectory = directory,
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in environment.ShellArguments) info.ArgumentList.Add(argument);
        info.ArgumentList.Add(command);
        return info;
    }
}
