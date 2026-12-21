using Monica.Core.Results;

namespace Monica.Core.Execution;

/// <summary>A callback failed or was canceled after the identified transaction committed.</summary>
/// <remarks>
/// Earlier callbacks completed and later callbacks were skipped. The original failure is preserved in
/// <see cref="Exception.InnerException"/>. Recover unfinished work without replaying the committed write.
/// An independent transaction has its own identity and says nothing about its caller's commit outcome.
/// </remarks>
public sealed class TransactionPostCommitException(
    Guid transactionId, int callbackNumber, int callbackCount, Exception innerException)
    : Exception($"Transaction '{transactionId}' committed. Callback {callbackNumber} of {callbackCount} failed. " +
        "Do not replay the committed write.", innerException)
{
    /// <summary>Gets the committed unit of work's identity.</summary>
    public Guid TransactionId { get; } = transactionId;

    /// <summary>Gets the failed callback's one-based position in registration order.</summary>
    public int CallbackNumber { get; } = callbackNumber;

    /// <summary>Gets the total number of callbacks registered on the owner.</summary>
    public int CallbackCount { get; } = callbackCount;

    /// <summary>Gets the owning execution's operation key, when available.</summary>
    public string? OperationKey { get; init; }

    /// <summary>Gets the owning execution's invocation identity, when available.</summary>
    public Guid? InvocationId { get; init; }

    /// <summary>Gets the correlation identifier shared by the failure log and the default error response.</summary>
    public string TraceId { get; } = ResultTraceId.Capture();
}
