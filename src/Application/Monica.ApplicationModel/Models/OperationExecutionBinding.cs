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
        Guid? invocationId = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var input = read(arguments);
        var target = services.GetRequiredKeyedService<TTarget>(OperationKey<TTarget>.Value);
        var features = new ExecutionFeatureCollection { InvocationId = invocationId };
        if (inputIndices.Length == 1 && arguments[inputIndices[0]] is { } value)
            features.Set(new OperationInput(value));
        else if (inputIndices.Length > 1)
            features.Set(new OperationInput(inputIndices.Select(index => arguments[index]).ToArray()));
        return await services.GetRequiredService<IExecutionPipeline>().ExecuteAsync<TInput, TResult>(
            _descriptor, input, target, () => invoke(target, input, cancellationToken), cancellationToken, features);
    }
}

internal static class OperationKey<T>
{
    internal static readonly object Value = new();
}

/// <summary>The business input excluding scalar keys. Local-only methods with several objects supply them in declaration order.</summary>
public sealed record OperationInput(object Value);
