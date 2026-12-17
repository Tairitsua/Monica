using Monica.Core.Results.Abstractions;
using Monica.ApplicationModel.Models;

namespace Monica.Application.Invocation.Abstractions;

/// <summary>Dispatches generated Local calls through the host's operation boundary.</summary>
/// <remarks>Generated clients resolve this scoped service at invocation time. Application hosts supply scope and caller-context handling.</remarks>
public interface ILocalApiInvoker
{
    /// <summary>Invokes an operation with caller cancellation and explicit transaction participation.</summary>
    /// <remarks>
    /// Shared retains an active logical unit of work's scope; otherwise it resolves the target and its dependencies
    /// in a fresh scope. Independent always uses a fresh scope. The target's policy decides whether to open a transaction.
    /// </remarks>
    Task<TResult> InvokeAsync<TResult>(IOperationExecutionBinding binding, object?[] arguments, CancellationToken cancellationToken = default,
        ApiTransaction transaction = ApiTransaction.Shared, Guid? invocationId = null)
        where TResult : class, IRemoteResultEnvelope<TResult>;
}
