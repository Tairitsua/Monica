using Monica.Core.Execution;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;

namespace Monica.Repository.UnitOfWork.Services.Behaviors;

/// <summary>
/// Executes one business operation inside the current scope's Monica transaction.
/// </summary>
/// <remarks>
/// Nested execution adapters join the current unit of work. The outermost behavior owns the commit; failure handling
/// is delegated to <see cref="IUnitOfWorkManager.RunAsync{T}(Func{Task{T}},Monica.Repository.UnitOfWork.Models.UnitOfWorkScopeOptions?,CancellationToken)"/>.
/// </remarks>
internal sealed class UnitOfWorkExecutionBehavior<TInput, TResult>(IUnitOfWorkManager unitOfWorkManager, IServiceProvider? services = null)
    : IExecutionBehavior<TInput, TResult>
{
    /// <inheritdoc />
    public async Task<TResult> ExecuteAsync(
        ExecutionContext<TInput> context,
        ExecutionDelegate<TResult> next)
    {
        context.Features.TryGet<UnitOfWorkScopeOptions>(out var options);
        if (options?.IsReadOnly == true && context.Descriptor.Intent == OperationIntent.Command)
            throw new InvalidOperationException("A Command cannot declare read-only UnitOfWorkScopeOptions. Use writable options or a Query.");
        // Inherit still requires the active owner's participation and failure checks.
        if (context.Descriptor.TransactionMode == ExecutionTransactionMode.Inherit && unitOfWorkManager.Current is null)
            return await next();
        using var execution = (services?.GetService(typeof(ExecutionScopeContext)) as ExecutionScopeContext)
            ?.Enter(services!, context.Descriptor, context.InvocationId);
        if (options is null)
        {
            var selected = context.Descriptor.TransactionDbContextTypes;
            if (selected is null && services?.GetService(typeof(ApplicationTransactionContexts)) is ApplicationTransactionContexts defaults)
                selected = defaults.Select(context.Descriptor);
            if (selected is not null || context.Descriptor.TransactionIsolationLevel is not null)
                options = new UnitOfWorkScopeOptions(selected, context.Descriptor.TransactionIsolationLevel);
        }
        if (context.Descriptor.IsReadOnly)
            options = (options ?? new UnitOfWorkScopeOptions()) with { IsReadOnly = true };
        if (context.Descriptor.Point != ApplicationExecutionPoints.Operation)
            return await unitOfWorkManager.RunAsync(next.Invoke, options, context.CancellationToken);

        // A valid rejection may commit. An invalid operation result must fail before the owner commits.
        return await unitOfWorkManager.RunAsync(async () =>
        {
            var result = await next();
            if (result is IResultEnvelope envelope) _ = envelope.IsSuccess();
            return result;
        }, options, context.CancellationToken);
    }
}
