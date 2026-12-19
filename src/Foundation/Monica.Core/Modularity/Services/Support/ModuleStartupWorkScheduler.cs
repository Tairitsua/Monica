using System.Diagnostics;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Models;

namespace Monica.Core.Modularity.Services.Support;

/// <summary>
/// Runs isolated work during service registration. Only the composition thread submits, joins and commits.
/// Workers publish completion under the same lock used for scheduling and diagnostics.
/// </summary>
internal sealed class ModuleStartupWorkScheduler(int maxConcurrency)
{
    private readonly object _gate = new();
    private readonly Dictionary<(Type Module, string Name), Item> _items = [];
    private readonly PriorityQueue<Item, (ModuleStartupWorkBarrier, int)> _queue = new();
    private readonly List<ModuleStartupWorkBarrierResult> _barriers = [];
    private int _active;
    private int _completionOrder;

    internal void Schedule(
        Type moduleType,
        ModuleKey moduleKey,
        int registrationOrder,
        string name,
        ModulePhase originPhase,
        ModuleStartupWorkBarrier barrier,
        Action work,
        Action<ModuleStartupWorkResult>? commit = null)
    {
        lock (_gate)
        {
            var sequence = _items.Count;
            var item = new Item(new ModuleStartupWorkResult(
                moduleType, moduleKey, registrationOrder, name, originPhase, barrier, sequence), work, commit);
            if (!_items.TryAdd((moduleType, name), item))
            {
                throw new InvalidOperationException(
                    $"Module {moduleType.FullName} already scheduled startup work named '{name}'.");
            }

            if (_active == maxConcurrency)
            {
                _queue.Enqueue(item, (barrier, sequence));
                return;
            }

            _active++;
            Dispatch(item);
        }
    }

    // Use a fresh pool callback for each item. Neither the submitter's nor a previous worker's ambient
    // execution context belongs to this module. Registration ownership is restored by ModuleRegistry.
    private void Dispatch(Item item) =>
        ThreadPool.UnsafeQueueUserWorkItem(static state => state.Scheduler.Execute(state.Item),
            (Scheduler: this, Item: item), preferLocal: false);

    private void Execute(Item item)
    {
        lock (_gate)
        {
            item.Result = item.Result with
            {
                StartedTimestamp = Stopwatch.GetTimestamp(),
                StartedAtUtc = DateTimeOffset.UtcNow
            };
        }

        Exception? failure = null;
        try
        {
            item.Work!();
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        lock (_gate)
        {
            item.Work = null;
            item.Result = item.Result with
            {
                CompletedTimestamp = Stopwatch.GetTimestamp(),
                CompletedAtUtc = DateTimeOffset.UtcNow,
                CompletionOrder = ++_completionOrder,
                Failure = failure
            };
            item.Completion.SetResult();
            if (_queue.TryDequeue(out var next, out _))
                Dispatch(next);
            else
                _active--;
        }
    }

    /// <summary>Joins exactly the work due here. No commit runs when any worker in the batch failed.</summary>
    internal ModuleStartupWorkBarrierResult? ReachBarrier(
        ModuleStartupWorkBarrier barrier,
        Action? barrierEntered = null)
    {
        Item[] due;
        long entered;
        DateTimeOffset enteredAtUtc;
        lock (_gate)
        {
            due = _items.Values.Where(item => item.Result.Barrier == barrier)
                .OrderBy(item => item.Result.RegistrationOrder).ThenBy(item => item.Result.Sequence).ToArray();
            if (due.Length == 0)
                return null;

            enteredAtUtc = DateTimeOffset.UtcNow;
            entered = Stopwatch.GetTimestamp();
        }

        barrierEntered?.Invoke();
        foreach (var item in due)
            item.Completion.Task.GetAwaiter().GetResult();

        var released = Stopwatch.GetTimestamp();
        var releasedAtUtc = DateTimeOffset.UtcNow;
        var results = due.Select(item => item.Result).ToArray();
        var pending = results.Where(item => item.CompletedTimestamp > entered).ToArray();
        var release = new ModuleStartupWorkBarrierResult(
            barrier, _barriers.Count, entered, released, enteredAtUtc, releasedAtUtc, results,
            pending.Select(item => new ModuleStartupWorkBarrierPendingResult(item.WorkItemId,
                Stopwatch.GetElapsedTime(entered, item.CompletedTimestamp!.Value))).ToArray(),
            pending.MaxBy(item => item.CompletionOrder)?.WorkItemId);
        lock (_gate)
            _barriers.Add(release);

        if (release.HasFailures)
            return release;

        foreach (var item in due)
        {
            var commit = item.Commit;
            item.Commit = null;
            commit?.Invoke(item.Result);
        }

        return release;
    }

    /// <summary>Joins outstanding workers after a failed registration, discarding unpublished callbacks.</summary>
    internal void Drain()
    {
        foreach (var item in _items.Values)
        {
            item.Commit = null;
            item.Completion.Task.GetAwaiter().GetResult();
        }
    }

    internal ModuleStartupWorkSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return new ModuleStartupWorkSnapshot(
                _items.Values.Select(item => item.Result)
                    .OrderBy(result => result.RegistrationOrder).ThenBy(result => result.Sequence).ToArray(),
                _barriers.ToArray());
        }
    }

    private sealed class Item(ModuleStartupWorkResult result, Action work, Action<ModuleStartupWorkResult>? commit)
    {
        internal ModuleStartupWorkResult Result = result;
        internal Action? Work = work;
        internal Action<ModuleStartupWorkResult>? Commit = commit;
        internal readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

/// <summary>Immutable worker observation. Diagnostic snapshots never own module callbacks.</summary>
internal sealed record ModuleStartupWorkResult(
    Type ModuleType,
    ModuleKey ModuleKey,
    int RegistrationOrder,
    string Name,
    ModulePhase OriginPhase,
    ModuleStartupWorkBarrier Barrier,
    int Sequence)
{
    internal string WorkItemId { get; } = $"startup-work-{Sequence:D6}";
    internal long SubmittedTimestamp { get; } = Stopwatch.GetTimestamp();
    internal DateTimeOffset SubmittedAtUtc { get; } = DateTimeOffset.UtcNow;
    internal long? StartedTimestamp { get; init; }
    internal DateTimeOffset? StartedAtUtc { get; init; }
    internal long? CompletedTimestamp { get; init; }
    internal DateTimeOffset? CompletedAtUtc { get; init; }
    internal int CompletionOrder { get; init; }
    internal Exception? Failure { get; init; }

    internal ModuleStartupWorkStatus Status => (StartedTimestamp, CompletedTimestamp, Failure) switch
    {
        (null, _, _) => ModuleStartupWorkStatus.Queued,
        (_, null, _) => ModuleStartupWorkStatus.Running,
        (_, _, null) => ModuleStartupWorkStatus.Succeeded,
        _ => ModuleStartupWorkStatus.Failed
    };
}

internal sealed record ModuleStartupWorkBarrierResult(
    ModuleStartupWorkBarrier Barrier,
    int Sequence,
    long EnteredTimestamp,
    long ReleasedTimestamp,
    DateTimeOffset EnteredAtUtc,
    DateTimeOffset ReleasedAtUtc,
    IReadOnlyList<ModuleStartupWorkResult> WorkItems,
    IReadOnlyList<ModuleStartupWorkBarrierPendingResult> PendingWorkItems,
    string? ReleasingWorkItemId)
{
    internal bool HasFailures => WorkItems.Any(static item => item.Failure is not null);
}

internal sealed record ModuleStartupWorkBarrierPendingResult(string WorkItemId, TimeSpan RemainingDuration);

internal sealed record ModuleStartupWorkSnapshot(
    IReadOnlyList<ModuleStartupWorkResult> WorkItems,
    IReadOnlyList<ModuleStartupWorkBarrierResult> Barriers);
