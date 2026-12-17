using Monica.UI.Hosting;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.UI.UIJobScheduler.Support;

/// <summary>An immutable request for a one-based scheduler page. Page size is clamped to 1–200 records.</summary>
public readonly record struct SchedulerPage(int Number, int Size);

/// <summary>One page of execution evidence in a declared scheduler order. Newest creation time is the default.</summary>
public readonly record struct ExecutionPageRequest(
    int Number,
    int Size,
    JobExecutionSortField SortField = JobExecutionSortField.CreatedAtUtc,
    bool SortDescending = true);

/// <summary>Tracks the active read on the component dispatcher. The component lifetime drains all reads on retirement.</summary>
internal sealed class SchedulerPaging<T>(
    OperationLifetime lifetime,
    int initialSize,
    Func<SchedulerPage, CancellationToken, Task<QueryResult<T>>> load)
{
    private CancellationTokenSource? _active;
    internal SchedulerPage Current { get; private set; } = new(1, Math.Clamp(initialSize, 1, 200));
    internal IReadOnlyList<T> Rows { get; private set; } = [];
    internal int Total { get; private set; }
    internal bool Loading { get; private set; } = true;
    internal long Revision { get; private set; }

    // A browser may still deliver input from the previous render after the next read has completed.
    internal bool IsCurrent(long revision) => !Loading && !lifetime.IsRetired && revision == Revision;

    internal async Task LoadAsync(SchedulerPage page)
    {
        if (lifetime.IsRetired) return;

        try
        {
            await lifetime.RunAsync(async token =>
            {
                using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                var previous = _active;
                _active = request;
                Loading = true;
                Current = new(Math.Max(1, page.Number), Math.Clamp(page.Size, 1, 200));
                try
                {
                    if (previous is not null) await previous.CancelAsync();
                    request.Token.ThrowIfCancellationRequested();
                    if (lifetime.IsRetired) return;
                    var captured = Current;
                    var result = await load(captured, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    // Linked cancellation callbacks can still be queued when retirement starts.
                    if (lifetime.IsRetired) return;
                    // A refresh may invalidate the last page. Never loop on a moving catalog.
                    if (result.TotalCount > 0 && (long)(captured.Number - 1) * captured.Size >= result.TotalCount)
                    {
                        captured = captured with { Number = 1 + (result.TotalCount - 1) / captured.Size };
                        result = await load(captured, request.Token);
                        request.Token.ThrowIfCancellationRequested();
                    }

                    lifetime.TryApply(() =>
                    {
                        if (_active != request) return;
                        Current = captured;
                        Total = result.TotalCount;
                        Rows = result.Items;
                        Revision++;
                    });
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                finally
                {
                    if (_active == request)
                    {
                        _active = null;
                        Loading = false;
                    }
                }
            });
        }
        catch (OperationCanceledException) when (lifetime.IsRetired) { }
    }
}
