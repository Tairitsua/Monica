using System.Linq.Expressions;
using Monica.Configuration.Models;

namespace Monica.Core.Configuration;

/// <summary>
/// Scoped editor for one local Managed definition. Reads the selected write target through the host's
/// configuration chain. Use ordinary Microsoft options for hot-path runtime consumption.
/// </summary>
/// <remarks>
/// All operations authorize the current caller. Edits are synchronous and invoked at most once.
/// No edit is replayed on a conflict. Access and storage failures during a read throw, and cancellation
/// before commit propagates. A committed change with follow-up failures is still applied.
/// </remarks>
public interface IOptionsEditor<T> where T : class
{
    /// <summary>Reads a detached candidate and the revision of the target used to construct it.</summary>
    Task<OptionsDocument<T>> ReadAsync(CancellationToken cancellationToken = default);

    /// <summary>Computes changes from a fresh document and commits against that same revision.</summary>
    Task<OptionsWriteResult> UpdateAsync(Action<IOptionsEdit<T>> edit, string reason,
        CancellationToken cancellationToken = default);

    /// <summary>Rejects stale edits, including a switch of target, before invoking the callback.</summary>
    Task<OptionsWriteResult> UpdateAsync(OptionsRevision expectedRevision, Action<IOptionsEdit<T>> edit,
        string reason, CancellationToken cancellationToken = default);
}

/// <summary>
/// A synchronous, single-use set of path edits. Selectors are chains of public CLR properties.
/// Paths use configuration aliases and keyed lists use the declared stable key.
/// </summary>
public interface IOptionsEdit<T>
{
    /// <summary>Detached input before editing. Only explicitly recorded changes are persisted.</summary>
    T Value { get; }

    /// <summary>Sets a path, including explicit null or an empty collection. Replaces the selected subtree.</summary>
    void Set<TValue>(Expression<Func<T, TValue>> property, TValue value);

    /// <summary>Removes the path from the write target, allowing lower-precedence input to apply.</summary>
    void Remove<TValue>(Expression<Func<T, TValue>> property);

    /// <summary>Adds one keyed item only when its key is absent. Returns whether an addition was staged.</summary>
    bool AddIfMissing<TItem>(Expression<Func<T, IEnumerable<TItem>>> list, TItem item) where TItem : class;

    /// <summary>Replaces an entire keyed item, creating it if missing.</summary>
    void UpsertItem<TItem>(Expression<Func<T, IEnumerable<TItem>>> list, TItem item) where TItem : class;

    /// <summary>Edits selected properties of an existing item without rewriting other fields or changing its key.</summary>
    void UpdateItem<TItem>(Expression<Func<T, IEnumerable<TItem>>> list, string key, Action<IOptionsEdit<TItem>> edit)
        where TItem : class;

    /// <summary>Removes an item by stable key. Missing items are ignored.</summary>
    void RemoveItem<TItem>(Expression<Func<T, IEnumerable<TItem>>> list, string key) where TItem : class;
}

/// <summary>
/// Identifies the exact write target. Store versions use zero for absence. Files use an opaque revision.
/// Pass the returned revision unchanged when submitting a reviewed edit.
/// </summary>
public sealed record OptionsRevision(string DefinitionKey, long Version);

/// <summary>
/// A candidate bound against the observed target, including inherited settings. This may differ from the
/// running process. Never submit Value as a replacement document or expose it directly as a UI model.
/// </summary>
public sealed record OptionsDocument<T>(T Value, OptionsRevision Revision, bool IsUnpersisted);

/// <summary>Outcome of an edit of one configuration definition.</summary>
public enum OptionsWriteStatus
{
    /// <summary>The target was committed. Inspect warnings for subsequent failures.</summary>
    Applied,
    /// <summary>The callback staged no edits.</summary>
    Unchanged,
    /// <summary>The target changed. Read again and recompute the change.</summary>
    Conflict,
    /// <summary>The proposed configuration was invalid.</summary>
    ValidationFailed,
    /// <summary>The caller lacks permission to read or change the configuration.</summary>
    Forbidden,
    /// <summary>The target could not be committed.</summary>
    Failed
}

/// <summary>A path-specific finding from candidate validation.</summary>
public sealed record OptionsWriteIssue(string Path, string Message);

/// <summary>Commit evidence for one target. Warnings refer to work after persistence, never retry on a warning alone.</summary>
public sealed record OptionsWriteResult(OptionsWriteStatus Status)
{
    /// <summary>True for a successful save or an edit that required no writes.</summary>
    public bool IsSuccess => Status is OptionsWriteStatus.Applied or OptionsWriteStatus.Unchanged;
    /// <summary>Diagnostic summary for the caller.</summary>
    public string? Message { get; init; }
    /// <summary>Validation errors associated with the proposed paths.</summary>
    public IReadOnlyList<OptionsWriteIssue> Issues { get; init; } = [];
    /// <summary>Non-fatal problems with audit, local refresh, notification or version capture.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
    /// <summary>Highest declared subtree impact across committed edits, or null when nothing was committed.</summary>
    public ConfigurationChangeImpact? Impact { get; init; }
}
