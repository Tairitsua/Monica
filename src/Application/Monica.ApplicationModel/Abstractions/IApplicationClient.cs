using Monica.ApplicationModel.Models;
using Monica.Core.Results.Abstractions;

namespace Monica.ApplicationModel.Abstractions;

/// <summary>Provides immutable transaction views of a generated client.</summary>
public interface IApplicationClient<out TContract>
{
    /// <summary>Returns a client for subsequent calls without changing the original client.</summary>
    TContract WithTransaction(ApiTransaction transaction);
}

/// <summary>Receives generated calls with arguments in declaration order excluding cancellation.</summary>
public interface IApplicationApiInvoker
{
    /// <summary>Dispatches a typed contract method in the requested transaction scope.</summary>
    Task<TResult> InvokeAsync<TResult>(string operationId, object?[] arguments,
        CancellationToken cancellationToken = default, ApiTransaction transaction = ApiTransaction.Shared)
        where TResult : class, IRemoteResultEnvelope<TResult>;
}
