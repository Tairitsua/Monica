namespace Monica.UI.Hosting;

/// <summary>Confirms internal navigation for locally edited form regions in the current document.</summary>
/// <remarks>
/// Layouts and their editors share one internal navigation handler per circuit. Give each region a
/// <c>data-mo-draft</c> attribute with a localized confirmation question. Replace the keyed region after
/// saving or discarding. Confirming departure leaves the native guard active if another handler vetoes it.
/// The first <c>input</c> event marks a region dirty, even while offline. For button-driven edits,
/// dispatch a bubbling <c>mo-draft-edit</c> event inside the region. <see cref="DocumentRecovery"/>
/// sends <c>mo-draft-connection</c> to mounted regions during transport recovery, with <c>detail</c>
/// equal to <c>offline</c>, <c>restored</c> or <c>expired</c> when local edits prevent replacement.
/// Editors own access to their text for copying. Explicit circuit pauses use the framework handler.
/// The guard does not persist values or replay commands. Applications own durable drafts and write reconciliation.
/// </remarks>
public partial class DraftNavigation;
