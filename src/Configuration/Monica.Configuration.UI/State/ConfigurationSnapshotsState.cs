using Monica.UI.Hosting;
using Microsoft.Extensions.Localization;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Core.Results;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.Configuration.UI.State;

/// <summary>Owns one history panel's bounded saved-snapshot list and explicit comparison pair.</summary>
/// <remarks>
/// Construct a separate instance for each page and await its disposal. Injected services are borrowed.
/// Facade reads are tokenless: retirement rejects late adoption and joins their actual completion rather than
/// claiming cancellation stopped them. Every selection, including a cache hit, supersedes older comparisons.
/// Live callers must observe operation failures; repeated disposal shares the actual retirement completion.
/// </remarks>
internal sealed class ConfigurationSnapshotsState : IAsyncDisposable
{
    private readonly Func<Task<Result<IReadOnlyList<ConfigurationSnapshotSummary>>>> _loadVersions;
    private readonly Func<long, long, Task<Result<ConfigurationSnapshotComparison>>> _compareVersions;
    private readonly Action<string> _reportError;
    private readonly IStringLocalizer<ConfigurationUIResource> _localizer;
    private readonly string _loadFailedText;
    private readonly OperationLifetime _lifetime = new();
    private readonly Dictionary<VersionComparisonCacheKey, ConfigurationSnapshotComparison> _comparisonCache = new();
    private IReadOnlyList<ConfigurationSnapshotSummary> _versions = [];
    private long _comparisonRequestId;
    private long _loadRequestId;
    private (long? Origin, long? Target) _requested;

    public ConfigurationSnapshotsState(IConfigurationSnapshots snapshots, MoNotifications notifications,
        IStringLocalizer<ConfigurationUIResource> localizer)
        : this(() => snapshots.ListAsync(limit: 200), (a, b) => snapshots.CompareAsync(a, b),
            message => notifications.Publish(message, MoNoticeKind.Error), localizer) { }

    internal ConfigurationSnapshotsState(
        Func<Task<Result<IReadOnlyList<ConfigurationSnapshotSummary>>>> loadVersions,
        Func<long, long, Task<Result<ConfigurationSnapshotComparison>>> compareVersions,
        Action<string> reportError, IStringLocalizer<ConfigurationUIResource> localizer)
    {
        _loadVersions = loadVersions;
        _compareVersions = compareVersions;
        _reportError = reportError;
        _localizer = localizer;
        _loadFailedText = localizer["Common:Errors:LoadFailed"];
    }

    public bool Loading { get; private set; } = true;
    public bool ComparisonLoading { get; private set; }
    /// <summary>
    /// Indicates an accepted successful list, including an empty list. Refresh admission retains that evidence
    /// until the newest request succeeds or fails; an accepted failure clears the list and this flag.
    /// </summary>
    public bool HasLoadedVersions { get; private set; }
    internal DateTimeOffset? ObservedAt { get; private set; }

    internal IReadOnlyList<ConfigurationSnapshotSummary> StaleVersions { get; private set; } = [];
    public bool HasLoadFailure => ErrorText is not null;
    public string? ErrorText { get; private set; }
    public string? ComparisonError { get; private set; }
    public bool IsDisposed => _lifetime.IsRetired;
    public ConfigurationSnapshotComparison? SelectedComparison { get; private set; }
    public long? SelectedHistoryVersion { get; private set; }
    public long? OriginVersion { get; private set; }
    public long? TargetVersion { get; private set; }

    /// <summary>Gets at most 200 loaded saved snapshots, newest first; this is not the total retained count.</summary>
    public IReadOnlyList<ConfigurationSnapshotSummary> Versions => _versions;

    /// <summary>Gets the latest loaded saved capture, not the current live configuration value.</summary>
    public ConfigurationSnapshotSummary? CurrentVersion => _versions.FirstOrDefault();
    public bool HasVersions => _versions.Count > 0;
    public bool HasVersion(long id) => _versions.Any(item => item.SnapshotId == id);

    /// <summary>
    /// Reloads the bounded list and compares the retained selection, or the third newest available capture against the latest.
    /// The accepted list remains available while refreshing; only the newest request can replace or invalidate it.
    /// </summary>
    public Task LoadAsync((long? Origin, long? Target)? selection = null) => _lifetime.RunAsync(async _ =>
    {
        long requestId = 0;
        _lifetime.TryApply(() =>
        {
            requestId = ++_loadRequestId;
            if (selection is { } pair) _requested = pair;
            ++_comparisonRequestId;
            Loading = true;
            ComparisonLoading = false;
            SelectedComparison = null;
            ComparisonError = null;
            ErrorText = null;
            _comparisonCache.Clear();
        });
        Result<IReadOnlyList<ConfigurationSnapshotSummary>> result;
        try { result = await _loadVersions(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { result = Result.Failure<IReadOnlyList<ConfigurationSnapshotSummary>>(exception.Message); }

        string? failure = null;
        var accepted = false;
        _lifetime.TryApply(() =>
        {
            if (requestId != _loadRequestId) return;
            Loading = false;
            var versions = result.Data;
            if (result.IsFailure() || versions is null)
            {
                failure = ErrorText = string.IsNullOrWhiteSpace(result.Message) ? _loadFailedText : result.Message;
                if (_versions.Count > 0) StaleVersions = _versions;
                _versions = [];
                HasLoadedVersions = false;
                ResetSelection();
                return;
            }
            StaleVersions = [];
            ObservedAt = DateTimeOffset.UtcNow;
            _versions = Array.AsReadOnly(versions.OrderByDescending(static version => version.SnapshotId).ToArray());
            HasLoadedVersions = true;
            accepted = true;
        });
        ReportFailure(failure);
        if (accepted && !IsDisposed && requestId == _loadRequestId)
            await CompareRequestedAsync();
    });

    /// <summary>Applies the URL selection once, including a change during an outstanding list read.</summary>
    public Task ApplyRouteAsync(long? origin, long? target) =>
        _requested == (origin, target) ? Task.CompletedTask : SelectComparisonAsync(origin, target);

    /// <summary>Compares loaded snapshots, including equal or reversed pairs. Missing IDs use the list defaults.</summary>
    public Task SelectComparisonAsync(long? origin, long? target) => SelectAsync(origin, target, origin);

    public Task SelectVersionAsync(long version) => SelectComparisonAsync(version, CurrentVersion?.SnapshotId);

    public Task CompareWithPreviousAsync(ConfigurationSnapshotSummary version)
    {
        var previous = _versions.SkipWhile(item => item.SnapshotId != version.SnapshotId).Skip(1).FirstOrDefault();
        if (previous is not null) return SelectAsync(previous.SnapshotId, version.SnapshotId, version.SnapshotId);
        _lifetime.TryApply(ResetSelection);
        return Task.CompletedTask;
    }

    private Task SelectAsync(long? origin, long? target, long? selected)
    {
        _requested = (origin, target);
        return Loading || !HasLoadedVersions ? Task.CompletedTask : CompareRequestedAsync(selected);
    }

    private Task CompareRequestedAsync(long? selected = null) => _lifetime.RunAsync(async _ =>
    {
        var origin = _requested.Origin ?? _versions.Take(3).LastOrDefault()?.SnapshotId;
        var target = _requested.Target ?? CurrentVersion?.SnapshotId;
        if (origin is not { } originVersion || target is not { } targetVersion ||
            !HasVersion(originVersion) || !HasVersion(targetVersion))
        {
            _lifetime.TryApply(() =>
            {
                ResetSelection();
                // Keep the exact IDs visible so correcting one side preserves the other selection.
                OriginVersion = origin;
                TargetVersion = target;
                if (_requested != default) ComparisonError = _localizer["Snapshots:Compare:OutsideList"];
            });
            return;
        }

        var key = new VersionComparisonCacheKey(originVersion, targetVersion);
        long requestId = 0;
        var needsLoad = false;
        _lifetime.TryApply(() =>
        {
            requestId = ++_comparisonRequestId;
            SelectedHistoryVersion = selected ?? origin;
            OriginVersion = origin;
            TargetVersion = target;
            SelectedComparison = null;
            ComparisonLoading = false;
            ComparisonError = null;
            if (_comparisonCache.TryGetValue(key, out var cached)) SelectedComparison = cached;
            else { ComparisonLoading = true; needsLoad = true; }
        });
        if (!needsLoad) return;

        Result<ConfigurationSnapshotComparison> result;
        try { result = await _compareVersions(originVersion, targetVersion); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { result = Result.Failure<ConfigurationSnapshotComparison>(exception.Message); }
        string? failure = null;
        _lifetime.TryApply(() =>
        {
            if (requestId != _comparisonRequestId) return;
            ComparisonLoading = false;
            var comparison = result.Data;
            if (result.IsFailure() || comparison is null)
            {
                failure = ComparisonError = string.IsNullOrWhiteSpace(result.Message) ? _loadFailedText : result.Message;
                return;
            }
            _comparisonCache[key] = comparison;
            SelectedComparison = comparison;
        });
        ReportFailure(failure);
    });

    private void ResetSelection()
    {
        ++_comparisonRequestId;
        SelectedHistoryVersion = OriginVersion = TargetVersion = null;
        SelectedComparison = null;
        ComparisonLoading = false;
        ComparisonError = null;
    }

    private void ReportFailure(string? failure)
    {
        if (failure is not null && !IsDisposed) _reportError($"{_loadFailedText}: {failure}");
    }

    public ValueTask DisposeAsync() => _lifetime.RetireAsync();
    private readonly record struct VersionComparisonCacheKey(long OriginVersion, long TargetVersion);
}
