namespace Monica.AI.Chat.Models;

/// <summary>A durable host-generated destination. A citation refers to the original successful tool step.</summary>
/// <param name="Destination">Stable logical destination name, never a URL.</param>
/// <param name="Parameters">Serialized destination parameters, revalidated by the host on open.</param>
/// <param name="Label">Display title.</param>
/// <param name="SourceStepId">Verified observation, absent for ordinary navigation.</param>
/// <param name="Outcome">Navigation receipt when an immediate visit was requested.</param>
public sealed record ChatDestinationLink(string Destination, string Parameters, string Label,
    string? SourceStepId = null, string? Outcome = null);
