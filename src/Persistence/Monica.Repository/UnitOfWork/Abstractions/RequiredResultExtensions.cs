using System.Runtime.CompilerServices;
using Monica.Core.Execution;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;

namespace Monica.Repository.UnitOfWork.Abstractions;

/// <summary>Expresses which results must succeed for the current operation to commit.</summary>
public static class RequiredResultExtensions
{
    /// <summary>Returns the original successful result or irrevocably aborts the active unit of work.</summary>
    /// <param name="result">The required step's result. Success does not imply a non-null payload.</param>
    /// <param name="manager">The manager from the calling operation's dependency injection scope.</param>
    /// <param name="source">Diagnostic step name. Defaults to the calling member.</param>
    /// <remarks>
    /// Catching the exception cannot restore commit eligibility. The owner rolls back all shared writes.
    /// Do not use this for optional steps or when the failure itself must be persisted.
    /// </remarks>
    /// <exception cref="TransactionRollbackOnlyException">The required step failed.</exception>
    /// <exception cref="InvalidOperationException">A failed step has no active unit of work to abort.</exception>
    public static TResult EnsureSuccess<TResult>(this TResult result, IUnitOfWorkManager manager,
        [CallerMemberName] string source = "") where TResult : IResultEnvelope
    {
        if (result.IsFailure())
        {
            var owner = manager.Current ?? throw new InvalidOperationException(
                "A failed required step needs an active unit of work to abort.");
            owner.Abort(ExecutionTransactionFailure.FromResult(source, result));
        }
        return result;
    }
}
