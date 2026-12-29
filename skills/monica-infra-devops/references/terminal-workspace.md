# Terminal workspace

Grant `Terminal.Execute` only to trusted host administrators. It permits local command execution as the host process identity. FileOps path restrictions do not apply. Browser owner keys partition in-memory sessions without providing authorization.

## Compose the host

Reference `Monica.DevOps` for the runtime and `Monica.DevOps.UI` for the Console workbench. The example shows the default limits.

```csharp
builder.AddMonica(monica =>
{
    monica.AddTerminal(options =>
    {
        options.DefaultTimeoutSeconds = 120;
        options.MaxTimeoutSeconds = 900;
        options.MaxOutputLines = 2_000;
        options.MaxHistoryEntries = 100;
    });
    monica.AddTerminalUI();
});
```

Complete the web host with `app.UseMonica()` and `app.MapMonica()`. `AddUIShell()` is optional. Both `/terminal` and every scoped `TerminalFacade` call require `Terminal.Execute`. Use `GetEnvironmentAsync()` to confirm the running host, shell, default directory and effective limits.

## Work in one command context

Each command runs in a fresh local shell without interactive stdin. Shell variables disappear between commands. Windows prefers Windows PowerShell and falls back to `cmd`. Other platforms use the detected shell. The session handles a standalone `cd` itself. Use relative, quoted or supported home paths. An invalid directory produces a nonzero exit code.

`CreateSessionAsync` accepts a name and starting directory. A blank or unavailable directory selects the host default. Only one command runs per session. Use `GetSessionsAsync(ownerKey)` to read detached snapshots. Loading history fills a draft and requires explicit submission. Commands trim surrounding whitespace.

To investigate an error, open its line number to show the retained command and surrounding output. This clears the stream and text filters. Apply filters again to narrow that command, or return to all output. The URL stores the session, a retained command reference (`turn`), stream and search text. Avoid sensitive values in URL searches. A command reference expires when its input is pruned or the output is cleared. Earlier output without a retained input cannot identify its command. Use the latest result or failure to verify execution status.

## Admission, cancellation and lifetime

1. `StartCommandAsync(ownerKey, sessionId, request)` returns a `TerminalCommandAcceptance` on success. Keep its `CommandId`. A fast command may already have finished. Process start can also fail after acceptance.
2. Use `WaitForCommandCompletionAsync(ownerKey, sessionId, commandId, ct)` or inspect session snapshots. Canceling the wait or leaving the route lets the command continue. A successful wait with null data means the session disappeared.
3. Capture `ActiveCommand.CommandId` before confirming cancellation. Pass it to `CancelCommandAsync(ownerKey, sessionId, expectedCommandId)`. Stale IDs fail. `CancellationRequested` confirms the request. `IsRunning` stays true through output and callback cleanup.
4. `CloseSessionAsync` removes the session and requests cancellation. A close receipt does not establish process termination. Host shutdown requests cancellation and waits for outstanding commands, including those from closed sessions.

For direct execution, `ExecuteCommandAsync` waits through completion and its token cancels the command itself. Output observers run serially. A stalled callback can delay shutdown indefinitely. Never await the command's completion inside its own observer.

## Execution and retained evidence

Check `ExitCode`, `Canceled` and `TimedOut` even on facade success. Timeout overrides are clamped between one second and the host maximum. After successful cleanup, cancellation and timeout both set `Canceled` with exit code `-1`. Timeout also sets `TimedOut`. Earlier effects remain.

Cancellation requests process-tree termination and allows 30 more seconds for process exit and stream completion. A surviving descendant can keep a stream open. Cleanup timeout or observer failure can fail the attempt. Match `LastExecutionFailure` and `LastResult` by command ID because an earlier result can remain visible.

Sessions retain input and output. Command results contain captured output. Stream order reflects observation, and stderr alone cannot establish failure. The line cap applies separately to each transcript and result. Zero retains no lines. Each tail also retains at most 4 MiB of UTF-16 text plus a truncation notice. A line exceeding 262144 UTF-16 characters, more than 4096 queued callbacks or more than 4 MiB of pending callback text fails the command and requests termination. Accepted callbacks still drain in order. `ClearOutputAsync` on an idle session clears retained output, truncation counts, result and failure evidence while preserving history and working directory.
