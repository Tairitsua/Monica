using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Components;

namespace Monica.UI.Shared.Components.Dialogs;

/// <summary>Presentation policy for a service-opened dialog. The dialog may further restrict dismissal.</summary>
public sealed record MoDialogOptions
{
    /// <summary>Optional CSS width. The component's explicit width takes precedence.</summary>
    public string? Width { get; init; }

    /// <summary>Allows Escape, backdrop and title-bar dismissal by default.</summary>
    public bool Dismissible { get; init; } = true;

    /// <summary>Cancel the session after successful navigation by default, independently of user dismissal.</summary>
    public bool CloseOnNavigation { get; init; } = true;
}

/// <summary>Result of a dialog decision. Cancellation never publishes a value.</summary>
public sealed record MoDialogOutcome(bool Accepted, object? Value);

/// <summary>
/// The owner receives this handle synchronously, before the dialog renders. The same handle cascades
/// to its content. Complete or cancel it at most once. Late decisions have no effect on other sessions.
/// </summary>
public sealed class MoDialogSession
{
    private readonly MoDialogs _owner;
    private readonly TaskCompletionSource<MoDialogOutcome> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal MoDialogSession(MoDialogs owner,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type componentType,
        string title, IDictionary<string, object?>? parameters, MoDialogOptions options)
    {
        _owner = owner;
        ComponentType = componentType;
        Title = title;
        Parameters = new ReadOnlyDictionary<string, object?>(parameters is null ? [] : new Dictionary<string, object?>(parameters));
        Options = options;
    }

    /// <summary>The rendered component type.</summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
    public Type ComponentType { get; }

    /// <summary>Localized default heading.</summary>
    public string Title { get; }

    /// <summary>Read-only snapshot of parameter names and values supplied at opening.</summary>
    public ReadOnlyDictionary<string, object?> Parameters { get; }

    /// <summary>Owner-selected presentation and navigation policy.</summary>
    public MoDialogOptions Options { get; }

    /// <summary>The final decision. Completion does not wait for renderer or component disposal.</summary>
    public Task<MoDialogOutcome> Completion => _completion.Task;

    /// <summary>Accepts the session with optional caller-defined data.</summary>
    public void Accept(object? value = null) => _owner.Finish(this, new(true, value));

    /// <summary>Retires this session without a result, including when its owner leaves.</summary>
    public void Cancel() => _owner.Finish(this, new(false, null));

    internal void Complete(MoDialogOutcome result) => _completion.TrySetResult(result);
}

/// <summary>
/// Scoped dialog owner. Place one <see cref="MoDialogOutlet"/> in the interactive document.
/// Each opened component renders its own <see cref="MoDialog"/> or <see cref="MoSideSheet"/>.
/// </summary>
public sealed class MoDialogs : IDisposable
{
    private static readonly MoDialogOptions Defaults = new();
    private readonly List<MoDialogSession> _sessions = [];
    private readonly Lock _gate = new();
    private bool _disposed;

    internal event Action? Changed;

    /// <summary>A snapshot in opening order. The last session is the top-level interaction target.</summary>
    public IReadOnlyList<MoDialogSession> Active
    {
        get { lock (_gate) return _sessions.ToArray(); }
    }

    /// <summary>Registers a dialog and returns its handle immediately, including before the first render.</summary>
    public MoDialogSession Open<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TComponent>(
        string title, IDictionary<string, object?>? parameters = null, MoDialogOptions? options = null)
        where TComponent : IComponent
    {
        var session = new MoDialogSession(this, typeof(TComponent), title, parameters, options ?? Defaults);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _sessions.Add(session);
        }
        Changed?.Invoke();
        return session;
    }

    /// <summary>Opens an encoded, localized question. The safe cancel action receives initial focus.</summary>
    public MoDialogSession OpenConfirmation(string title, string message, string confirmLabel, string cancelLabel, bool danger = false) =>
        Open<MoConfirmation>(title, new Dictionary<string, object?>
        {
            [nameof(MoConfirmation.Message)] = message,
            [nameof(MoConfirmation.ConfirmLabel)] = confirmLabel,
            [nameof(MoConfirmation.CancelLabel)] = cancelLabel,
            [nameof(MoConfirmation.Danger)] = danger
        });

    /// <summary>Asks a question and returns true only on explicit approval.</summary>
    public async Task<bool> ConfirmAsync(string title, string message, string confirmLabel, string cancelLabel, bool danger = false)
    {
        var decision = await OpenConfirmation(title, message, confirmLabel, cancelLabel, danger).Completion;
        return decision.Accepted;
    }

    internal void Finish(MoDialogSession session, MoDialogOutcome result)
    {
        lock (_gate)
        {
            if (!_sessions.Remove(session)) return;
            session.Complete(result);
        }
        Changed?.Invoke();
    }

    internal void Retire(bool navigation)
    {
        lock (_gate)
        {
            if (!navigation) _disposed = true;
            for (var index = _sessions.Count - 1; index >= 0; index--)
            {
                var session = _sessions[index];
                if (navigation && !session.Options.CloseOnNavigation) continue;
                _sessions.RemoveAt(index);
                session.Complete(new(false, null));
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Seals this scope and cancels all pending decisions.</summary>
    public void Dispose() => Retire(false);
}
