using System.Diagnostics;
using Monica.DevOps.Git.Models;

namespace Monica.DevOps.Git.Services;

internal sealed class GitSyncHistory(TimeProvider? timeProvider)
{
    private const int MAX_COMPLETED = 200;
    private const int MAX_PER_REPOSITORY = 25;
    private readonly object _gate = new();
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly DateTimeOffset _startedAtUtc = timeProvider?.GetUtcNow() ?? ProcessStartedAt();
    private readonly Dictionary<Guid, GitSyncHistoryEntry> _active = [];
    private readonly List<GitSyncHistoryEntry> _completed = [];
    private DateTimeOffset? _evictedThroughUtc;

    internal GitSyncHistoryEntry Start(GitRepositoryRegistration registration, GitHistoryOperation operation,
        GitSyncTrigger? trigger, string? branch)
    {
        lock (_gate)
        {
            var entry = new GitSyncHistoryEntry(Guid.NewGuid(), registration.Id, operation, trigger,
                _clock.GetUtcNow(), null, null, GitHistoryOutcome.Syncing, branch, null, null, false, null, null);
            _active.Add(entry.Id, entry);
            return entry;
        }
    }

    internal void SetTarget(GitSyncHistoryEntry entry)
    {
        lock (_gate)
        {
            _active[entry.Id] = entry;
        }
    }

    internal void Complete(GitSyncHistoryEntry entry, long started)
    {
        lock (_gate)
        {
            var completed = entry with
            {
                CompletedAtUtc = _clock.GetUtcNow(),
                DurationMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds
            };
            _active.Remove(entry.Id);
            _completed.Add(completed);

            var count = 0;
            for (var index = _completed.Count - 1; index >= 0; index--)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(_completed[index].RepositoryId, entry.RepositoryId)
                    && ++count > MAX_PER_REPOSITORY)
                {
                    Evict(index);
                    break;
                }
            }

            if (_completed.Count > MAX_COMPLETED)
                Evict(0);
        }
    }

    internal GitSyncHistorySnapshot Capture()
    {
        lock (_gate)
        {
            var entries = _completed.Concat(_active.Values)
                .OrderByDescending(entry => entry.ActivityAtUtc).ThenByDescending(entry => entry.Id).ToArray();
            return new(_startedAtUtc, _clock.GetUtcNow(), _evictedThroughUtc, Array.AsReadOnly(entries));
        }
    }

    private static DateTimeOffset ProcessStartedAt()
    {
        using var process = Process.GetCurrentProcess();
        return new DateTimeOffset(process.StartTime.ToUniversalTime());
    }

    private void Evict(int index)
    {
        var at = _completed[index].ActivityAtUtc;
        if (_evictedThroughUtc is null || at > _evictedThroughUtc)
            _evictedThroughUtc = at;
        _completed.RemoveAt(index);
    }
}
