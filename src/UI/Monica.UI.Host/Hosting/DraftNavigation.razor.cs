namespace Monica.UI.Hosting;

/// <summary>Confirms internal navigation for locally edited form regions in the current document.</summary>
/// <remarks>
/// Render once in an interactive layout. Mark each region with <c>data-mo-draft</c> containing a localized
/// confirmation question. Replace the keyed region after saving or discarding. A confirmation never marks a
/// mounted region clean, so cancellation by another navigation handler cannot disable the native unload guard.
/// The first <c>input</c> event marks a region dirty, even while offline. If the original circuit expires,
/// <see cref="DocumentRecovery"/> keeps those fields available to copy and asks before a full reload.
/// The guard does not persist values or replay commands. Applications own durable drafts and write reconciliation.
/// </remarks>
public partial class DraftNavigation;
