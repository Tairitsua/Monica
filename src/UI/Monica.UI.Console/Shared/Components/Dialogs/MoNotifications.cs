using System.Diagnostics;

namespace Monica.UI.Shared.Components.Dialogs;

/// <summary>Semantic importance of a Console notification.</summary>
public enum MoNoticeKind
{
    /// <summary>Transient informational status.</summary>
    Info,
    /// <summary>Transient successful action.</summary>
    Success,
    /// <summary>Persistent caution requiring dismissal.</summary>
    Warning,
    /// <summary>Persistent failure announced immediately.</summary>
    Error
}

/// <summary>One localized plain-text notification. Identical messages can be dismissed independently.</summary>
public sealed class MoNotice
{
    internal MoNotice(string message, MoNoticeKind kind)
    {
        Message = message;
        Kind = kind;
        if (kind is MoNoticeKind.Info or MoNoticeKind.Success) VisibleTime = new();
    }

    // The item owns its cancellable delay. Elapsed display time follows the notice between outlets.
    internal Stopwatch? VisibleTime { get; }

    /// <summary>Localized plain text.</summary>
    public string Message { get; }

    /// <summary>Presentation and announcement policy.</summary>
    public MoNoticeKind Kind { get; }
}

/// <summary>
/// Scoped status announcements. Place a <see cref="MoNotificationOutlet"/> at the interactive document root.
/// A new modal receives future notices and persistent alerts. Transient notices stay at their original
/// outlet while it is open so a previous success never appears inside an unrelated dialog.
/// </summary>
public sealed class MoNotifications
{
    private const int CAPACITY = 5;
    private readonly Lock _gate = new();
    private readonly List<(MoNotice Notice, Action? Owner)> _notices = [];
    private readonly List<Action> _targets = [];

    /// <summary>A snapshot of the five most recent notices that have not expired or been dismissed.</summary>
    public IReadOnlyList<MoNotice> Active
    {
        get { lock (_gate) return _notices.Select(item => item.Notice).ToArray(); }
    }

    /// <summary>Publishes localized text. Information and success messages expire after six seconds on screen, excluding hover and focus.</summary>
    public void Publish(string message, MoNoticeKind kind = MoNoticeKind.Info)
    {
        Action? refresh;
        Action? evicted = null;
        lock (_gate)
        {
            if (_notices.Count == CAPACITY)
            {
                evicted = _notices[0].Owner;
                _notices.RemoveAt(0);
            }

            refresh = _targets.LastOrDefault();
            var owner = kind is MoNoticeKind.Warning or MoNoticeKind.Error ? null : refresh;
            _notices.Add((new MoNotice(message, kind), owner));
        }

        if (evicted != refresh) evicted?.Invoke();
        refresh?.Invoke();
    }

    /// <summary>Dismisses only the requested notice.</summary>
    public void Dismiss(MoNotice notice)
    {
        Action? refresh;
        lock (_gate)
        {
            var index = _notices.FindIndex(item => item.Notice == notice);
            if (index < 0) return;
            refresh = _notices[index].Owner ?? _targets.LastOrDefault();
            _notices.RemoveAt(index);
        }
        refresh?.Invoke();
    }

    internal void Attach(Action target, bool modal)
    {
        Action? previous;
        lock (_gate)
        {
            previous = _targets.LastOrDefault();
            if (modal) _targets.Add(target);
            else _targets.Insert(0, target);
            if (previous is null) TransferTransient(null, target);
        }
        previous?.Invoke();
    }

    internal void Detach(Action target)
    {
        Action? next;
        lock (_gate)
        {
            _targets.Remove(target);
            next = _targets.LastOrDefault();
            TransferTransient(target, next);
        }
        next?.Invoke();
    }

    internal IReadOnlyList<MoNotice> For(Action target)
    {
        lock (_gate)
        {
            var active = _targets.LastOrDefault();
            return _notices.Where(item => (item.Owner ?? active) == target).Select(item => item.Notice).ToArray();
        }
    }

    private void TransferTransient(Action? previous, Action? next)
    {
        for (var i = 0; i < _notices.Count; i++)
        {
            var (notice, owner) = _notices[i];
            if (owner == previous && notice.Kind is MoNoticeKind.Info or MoNoticeKind.Success)
                _notices[i] = (notice, next);
        }
    }
}
