using Monica.SignalR.Models;

namespace Monica.SignalR.Metrics;

/// <summary>
/// Describes a SignalR client target selected by <see cref="Microsoft.AspNetCore.SignalR.IHubClients{T}"/>.
/// </summary>
internal sealed class SignalRSendTarget
{
    /// <summary>
    /// Gets the target kind.
    /// </summary>
    public SignalRSendTargetKind Kind { get; init; }

    /// <summary>
    /// Gets the target identifiers when they are available and capture is enabled.
    /// </summary>
    public IReadOnlyList<string> Identifiers { get; init; } = [];

    /// <summary>
    /// Gets the human-friendly display names aligned by index with <see cref="Identifiers"/>.
    /// </summary>
    /// <remarks>
    /// Entries are empty when no display name could be resolved, for example when a user target has no live
    /// connection. Display names never take part in metric identity, so a target row keeps its identity even when
    /// the resolved names change between sends.
    /// </remarks>
    public IReadOnlyList<string> IdentifierDisplayNames { get; init; } = [];

    /// <summary>
    /// Gets the number of explicit target or exclusion identifiers supplied for this target selection.
    /// </summary>
    /// <remarks>
    /// This is not a recipient count or connected client count. <see cref="SignalRSendTargetKind.All"/> has no
    /// explicit target identifiers, so the value is zero.
    /// </remarks>
    public int TargetCount { get; init; }

    /// <summary>
    /// Creates an unqualified target descriptor.
    /// </summary>
    public static SignalRSendTarget Create(SignalRSendTargetKind kind)
    {
        return new SignalRSendTarget
        {
            Kind = kind,
            TargetCount = kind == SignalRSendTargetKind.All ? 0 : 1
        };
    }

    /// <summary>
    /// Creates a target descriptor for one identifier.
    /// </summary>
    public static SignalRSendTarget Create(SignalRSendTargetKind kind, string identifier, bool includeIdentifier)
    {
        return Create(kind, [identifier], includeIdentifier);
    }

    /// <summary>
    /// Creates a target descriptor, preserving the order and multiplicity of the supplied identifiers.
    /// </summary>
    public static SignalRSendTarget Create(
        SignalRSendTargetKind kind,
        IReadOnlyList<string> identifiers,
        bool includeIdentifiers,
        IReadOnlyDictionary<string, string>? displayNames = null)
    {
        if (!includeIdentifiers || identifiers.Count == 0)
        {
            return new SignalRSendTarget { Kind = kind, TargetCount = identifiers.Count };
        }

        var captured = identifiers.ToArray();
        var names = new string[captured.Length];
        for (var index = 0; index < captured.Length; index++)
        {
            names[index] = displayNames?.GetValueOrDefault(captured[index] ?? string.Empty) ?? string.Empty;
        }

        return new SignalRSendTarget
        {
            Kind = kind,
            Identifiers = captured,
            IdentifierDisplayNames = names,
            TargetCount = identifiers.Count
        };
    }
}
