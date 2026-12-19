namespace Monica.UI.Diff.State;

/// <summary>One complete comparison, its exact inputs and the time the reader accepted it.</summary>
public sealed record DiffComparisonEvidence(long Revision, DiffComparisonInput Input, DiffResult.Completed Result, DateTimeOffset ReceivedAt);

/// <summary>A failed or over-budget attempt. The reader localizes the error without disclosing inputs or exception messages.</summary>
public sealed record DiffComparisonFailure(long Revision, DiffComparisonInput Input, bool TooLarge);

/// <summary>One atomic read of the controller's draft, accepted evidence, and operation state.</summary>
public sealed record DiffComparisonState(
    long DraftRevision, DiffComparisonInput? Draft, DiffComparisonEvidence? Accepted,
    DiffComparisonFailure? Failure, bool IsBusy, bool HasPendingRequest, bool IsRetired)
{
    /// <summary>Whether the accepted comparison matches the current draft.</summary>
    public bool IsAcceptedCurrent => Accepted is not null && Accepted.Input == Draft;
    /// <summary>Whether the failure belongs to the current draft.</summary>
    public bool IsFailureCurrent => Failure is not null && Failure.Input == Draft;
}
