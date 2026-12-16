namespace Monica.UI.Hosting;

/// <summary>Confirms internal navigation for locally edited form regions in the current document.</summary>
/// <remarks>
/// Render once in an interactive layout. Mark each region with <c>data-mo-draft</c> containing a localized
/// confirmation question. Replace the keyed region after saving or discarding. A confirmation never marks a
/// mounted region clean, so cancellation by another navigation handler cannot disable the native unload guard.
/// The guard does not persist values or replay commands.
/// </remarks>
public partial class DraftNavigation;
