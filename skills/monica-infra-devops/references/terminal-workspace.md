# Terminal workspace

Use Terminal to execute a command in the Monica host's local process environment and inspect its retained output. This is a fresh shell for each command, not a PTY, remote connection, interactive shell, or stdin terminal.

## Compose the host

Register the underlying capability and UI through the host's existing Monica composition:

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

These are framework option defaults, not evidence that a running host uses them. `AddTerminalUI` requires Terminal, localization and Shell through its module dependencies. In a complete web host retain the ordinary `app.UseMonica()` and `app.MapMonica()` lifecycle. See `$monica-infra-ui` (`references/shell-and-access.md`) for shell composition and page policy configuration.

The single public route is `/ui/terminal`, registered under Infrastructure. It has no built-in page-specific access policy. The host owns authentication and authorization for local command execution. Browser owner keys partition in-memory sessions; they do not authenticate a user or grant execution permission. A session working directory is a command target, not a sandbox. FileOps path rules do not constrain Terminal.

The environment detector, command runner and session service are host singletons. The facade is scoped and borrowed by a page. The session singleton owns actual commands and async shutdown; a routed visit owns only its reads, short admission calls, draft, polling and presentation work.

## Work in one command context

The target band identifies the selected session and its exact directory. Its finding uses a fixed number of lines. Open command evidence for the full command and directory when the summary is shortened. During execution the captured starting directory belongs to the current command; the session directory and a previous result's directory are separate evidence. Session and host details distinguish the host default directory from the application base directory, shell executable and arguments, OS description, architecture and runtime identifier. A runtime identifier is not a loaded .NET patch version.

History, Session & host, and command evidence stay on the Terminal route. On wide screens History opens beside the transcript. At compact widths it uses the same `MoSideSheet` (see `$monica-ui-components`, `references/visual-components.md#modal-evidence-side-sheets`) as the other evidence views.

History filters all retained commands in reverse order and preserves duplicates. Loading a history entry or example fills the draft. Up and Down recall commands or restore the draft that preceded recall. Run explicitly submits the draft with the selected timeout. The picker includes the effective host default and maximum and offers standard presets within that range.

The route accepts `session`, `stream`, `q`, `historyQ` and `sheet`. The session ID resolves only within the current browser owner partition. The stream filter accepts `input`, `stdout`, `stderr` and `system`. The drawer accepts `host`, `history`, `current`, `result` and `failure`. Filter edits replace the current history entry. Session changes and drawer openings create entries that can be revisited with browser history.

The transcript scrolls inside the workbench. The ribbon also scrolls horizontally as command turns accumulate. For a command still running after 180 ms, the progress bar overlays the first transcript row and offers cancellation and command details.

Output follows new lines until the reader scrolls upward or jumps to a command turn from the ribbon. The Jump to latest action appears inside the transcript when following is paused. Use it or scroll back to the end to resume following. Transcript search and stream counts describe the retained window. Appends and layout changes preserve the reader’s follow choice. Browser input can arrive after the scroll position has already moved to the top, so upward intent still pauses a scrollable transcript.

Create a session with an optional custom name and starting directory. The creation form starts from the selected directory when available. A blank or unavailable directory resolves to the host default. Operators can switch or create sessions while a command runs elsewhere in the partition. Run, clear and draft reuse require the selected session to be idle. Closing a running session requests cancellation for its admitted command. Closing the final visible session through the page creates a replacement.

The draft is shared across selection within one visit. Native typing and selection stay in the browser while edits synchronize with the visit. History recall, draft reuse and acceptance can replace the input when a newer browser edit has not changed it. Start freezes the owner, session and trimmed command before awaiting presentation. A rejected start retains the draft. Acceptance clears only the submitted draft generation, so a queued newer edit survives. Commands trim surrounding whitespace and preserve interior text; the module does not promise an unchanged copy of surrounding whitespace.

## Execution and retained evidence

On Windows the detector prefers `powershell.exe` with `-NoLogo -NoProfile -ExecutionPolicy Bypass -Command`, falling back to `cmd /C`. Other platforms select the detected shell. Each submitted shell command starts a new process; shell variables and ordinary shell-local state do not persist to the next command. Output is captured as plaintext line frames with input, stdout, stderr and system stream identity. It is not an ANSI terminal emulator, and there is no interactive input stream.

The session service handles its dedicated `cd` command without starting a shell. Relative, quoted and supported home paths update the session directory for later commands. An invalid directory is an ordinary nonzero command result. Do not treat compound shell expressions beginning with `cd` as a supported shell parser or imply Windows `cd /d` semantics.

Timeout overrides are clamped to at least one second and the configured maximum. Timeout results have `TimedOut=true`, `Canceled=true` and exit code `-1`; explicit cancellation has `Canceled=true` and exit code `-1`. Neither rolls back effects already performed by a command. A successful facade envelope can contain a nonzero process exit, cancellation or timeout; inspect the result itself.

Retained session output includes submitted input, while a command result contains captured command output. Session and per-result retention use the configured line limit and explicit truncation frames. The session reports the cumulative number of earlier lines removed since clear, excluding the notice itself. A zero cap retains no transcript lines and commands can still execute. This is a line-retention policy, not a bound on line length, bytes, transient capture or the async observer queue. Streams retain the order observed by the runner, not a guaranteed OS-level merged stdout/stderr chronology. Blank and whitespace-only lines remain evidence. Stderr presence alone does not prove command failure.

Clear takes an idle session and removes retained output, its cumulative truncation count, latest result and failed-attempt evidence while preserving history and the session directory. A later active or failed command does not erase the previous completed result. Producer/start/observer failure is separate from a completed result and includes the failed command identity; the UI does not invent an exit code for it.

## Admission, cancellation and lifetime

`TerminalFacade.StartCommandAsync(owner, sessionId, request)` returns `Result<TerminalCommandAcceptance>`. Its command ID and detached session capture prove admission only. A fast command may already have completed in that capture; a later process-start failure is visible in `LastExecutionFailure`. The page awaits completion of its own admitted commands to publish a fresh result as soon as the host records it. It continues polling for streamed output and for changes from other tabs, including while idle.

Leaving the route retires the visit without canceling the host-owned command or waiting for its duration. Returning reads actual running state and can request cancellation. A visit requests command-field focus only for a command it admitted, with the matching session and eligible draft generation; reentry or another visit's completion does not take focus.

`CancelCommandAsync(owner, sessionId, expectedCommandId)` targets that captured command, never whichever command happens to run later. A stale identity fails. Request completion joins cancellation callbacks and returns current evidence; it does not establish process exit. `ActiveCommand.CancellationRequested` remains distinct from completion. Running state remains true through associated process exit, stream EOF and async output-observer drainage, or until the drainage grace period elapses.

The runner requests process-tree termination on cancel or timeout, then awaits the associated process, stream EOF and output producers with an uncanceled cleanup path bounded by a fixed, non-configurable 30-second drainage grace period. A descendant that inherited the redirected streams keeps EOF from arriving; a shell that already exited is not killed. When the grace period elapses, the command fails with a timeout failure naming the unconfirmed process exit and stream end instead of staying running. No result is adopted and the previous completed result is preserved. The descendant keeps running; its later output is not observed and the abandoned streams are closed. Associated-process exit does not prove that every descendant terminated. A failed kill or unfinished observer cannot be reported as completed cancellation merely to release session admission. Duration measures the runner operation through output/observer drainage, not CPU usage or a live progress estimate.

The singleton service retains active producers after a direct caller closes a running session. `CloseSessionAsync` removes that session and requests cancellation; its receipt is not a drained-process receipt. Missing close is idempotent. Host-owned async disposal stops new admission, requests cancellation and joins actual producers, including those removed from the visible catalog. Each join ends when the producer completes or its drainage grace period elapses; a producer that outlives it is reported as a retirement failure. Host shutdown and route departure are separate lifetimes.

## Direct consumers

Read, list, and create operations return detached `TerminalSessionSnapshot` values. Environment reads return `TerminalEnvironmentSnapshot` with the host identity and the effective timeout, output and history limits. `TerminalActiveCommandSnapshot.StartedAt` is the host admission instant. `EffectiveTimeoutSeconds` is the process timeout captured at admission. Collections and output-line records are immutable; retaining or copying a snapshot cannot mutate server identity, working directory, transcript or results. Use service operations for changes.

The cancel API requires `expectedCommandId` and returns `Result<TerminalSessionSnapshot>` at the facade. Capture `session.ActiveCommand.CommandId` before awaiting any confirmation or rendering work. Await `CloseSessionAsync` for the session removal and cancellation-request receipt.

`ExecuteCommandAsync` retains its direct await-to-completion API over the same producer as Start. Its caller token explicitly cancels execution; do not pass a route-lifetime token when continued execution is intended. Its optional output observer is invoked serially and awaited. Synchronous and late observer faults remain observable after process/output cleanup; callbacks must not await their own command completion. The service stores immutable results separately from the returned mutable direct-completion DTO, so subsequent caller mutation cannot change retained evidence.
