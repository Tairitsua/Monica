using System.Diagnostics;
using Monica.ApplicationModel.Abstractions;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core.Execution;

namespace Monica.ApplicationModel.Models;

/// <summary>Closed, generated method adapter. Target creation and disposal belong to the current DI scope.</summary>
public sealed class OperationExecutionBinding<TTarget, TInput, TResult>(
    string operationId, MethodInfo method, MethodInfo? declaration, OperationIntent intent,
    Func<object?[], TInput> read, Func<TTarget, TInput, CancellationToken, Task<TResult>> invoke, params int[] inputIndices)
    : IOperationExecutionBinding where TTarget : class
{
    private readonly ExecutionDescriptor _descriptor =
        ExecutionDescriptor.ForOperation<TInput, TResult>(operationId, typeof(TTarget), method, declaration, intent);

    /// <inheritdoc />
    public Type ImplementationType => typeof(TTarget);

    /// <inheritdoc />
    public MethodInfo Method => _descriptor.EntryMethod!;

    /// <inheritdoc />
    public void Register(IServiceCollection services) =>
        services.TryAddKeyedTransient<TTarget>(OperationKey<TTarget>.Value);

    /// <inheritdoc />
    public async Task<object?> ExecuteAsync(IServiceProvider services, object?[] arguments, CancellationToken cancellationToken,
        Guid? invocationId = null, OperationHttpBinding? transport = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var activity = ApplicationExecutionPoints.StartActivity(_descriptor.DisplayName, ActivityKind.Internal);
        if (activity is { IsAllDataRequested: true } && services.GetService<IApplicationModel>() is { } model &&
            model.Operations.TryGetValue(_descriptor.DisplayName, out var operation))
        {
            activity.SetTag("monica.app.id", model.AppId);
            activity.SetTag("monica.role.id", operation.RoleId);
            activity.SetTag("monica.invocation.id", invocationId?.ToString("D"));
            activity.SetTag("monica.transport", transport is null ? "local" :
                transport == operation.InternalRpcBinding ? "internal_rpc" : "public_http");
            activity.SetTag("monica.transport.binding.id", transport?.TransportBindingId);
        }

        try
        {
            var input = read(arguments);
            var target = services.GetRequiredKeyedService<TTarget>(OperationKey<TTarget>.Value);
            var features = new ExecutionFeatureCollection { InvocationId = invocationId };
            if (transport is not null) features.Set(transport);
            if (inputIndices.Length == 1 && arguments[inputIndices[0]] is { } value)
                features.Set(new OperationInput(value));
            else if (inputIndices.Length > 1)
                features.Set(new OperationInput(inputIndices.Select(index => arguments[index]).ToArray()));
            var result = await services.GetRequiredService<IExecutionPipeline>().ExecuteAsync<TInput, TResult>(
                _descriptor, input, target, () => invoke(target, input, cancellationToken), cancellationToken, features);
            // This boundary also covers non-transactional queries and short-circuited operations.
            var success = result is not IResultEnvelope envelope || envelope.IsSuccess();
            activity?.SetStatus(success ? ActivityStatusCode.Ok : ActivityStatusCode.Error);
            return result;
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag("error.type", exception.GetType().FullName);
            throw;
        }
    }
}

internal static class OperationKey<T>
{
    internal static readonly object Value = new();
}

/// <summary>The business input excluding scalar keys. Local-only methods with several objects supply them in declaration order.</summary>
public sealed record OperationInput(object Value);
