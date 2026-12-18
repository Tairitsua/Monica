# Poll an interactive Blazor page

Load the initial snapshot in `OnInitializedAsync` or `OnParametersSetAsync`. Start one page-owned loop after that snapshot renders interactively. A partial render while the first read is pending can already have `firstRender == true`.

## Run one read at a time

This standalone Blazor fragment assumes a fixed target, a single polling owner and no competing writer. In a Monica component that already tracks work with [OperationLifetime](blazor-best-practices.md#22-bound-async-work-to-the-component-lifetime), start the loop once via `_visit.RunAsync(PollAsync)` and retire it with the visit. The page supplies `HasSnapshot`, `ReadSnapshotAsync` and `ApplySnapshot`. The timer resumes on the renderer's synchronization context. The loop explicitly requests a render after each update.

```razor
@implements IAsyncDisposable

@code {
    private readonly CancellationTokenSource _stop = new();
    private Task? _poll;

    protected override void OnAfterRender(bool firstRender)
    {
        if (HasSnapshot && _poll is null && !_stop.IsCancellationRequested)
            _poll = PollAsync(_stop.Token);
    }

    private async Task PollAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                var snapshot = await ReadSnapshotAsync(token);
                if (token.IsCancellationRequested) return;

                ApplySnapshot(snapshot);
                StateHasChanged();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            await DispatchExceptionAsync(error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await Task.WhenAll(_stop.CancelAsync(), _poll ?? Task.CompletedTask); }
        finally { _stop.Dispose(); }
    }
}
```

Represent recoverable read failures in the page state. Keep the last good readings, their timestamp and controls mounted, and mark the data stale. Unexpected exceptions above end the loop and reach Blazor's error handling. See `UIExecutionTimingPage` for a workbench with a separate polling state owner.

## Coordinate other work

- Include the initial read and any manual refresh in the page's [lifetime management](blazor-best-practices.md#22-bound-async-work-to-the-component-lifetime). If actions can overlap, serialize them or [discard superseded results](adaptive-list-table-pattern.md#own-server-queries-and-selection).
- For a variable interval, keep one timer and update its `Period` while active. To replace a loop, cancel and await the previous one before starting another. Disposing a timer alone leaves any read already in progress running.
- For events outside the renderer, marshal the update through `InvokeAsync`. Check that the page and target are still current inside the callback.
