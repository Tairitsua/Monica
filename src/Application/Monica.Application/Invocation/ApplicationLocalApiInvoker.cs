using Microsoft.Extensions.DependencyInjection;
using Monica.Application.Abstractions;
using Monica.Core.Identity;
using Monica.Core.ExceptionHandling.Abstractions;
using Monica.Core.Execution;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.Application.Invocation.Abstractions;
using Monica.ApplicationModel.Models;

namespace Monica.Application.Invocation;

internal sealed class ApplicationLocalApiInvoker(
    IServiceScopeFactory scopes,
    ExecutionScopeContext operation,
    ICallerPrincipalResolver caller,
    CallerPrincipalScope principalContext,
    IEnumerable<IApplicationOperationContributor> contributors) : ILocalApiInvoker
{
    public async Task<TResult> InvokeAsync<TResult>(IOperationExecutionBinding binding, object?[] arguments, CancellationToken cancellationToken = default,
        ApiTransaction transaction = ApiTransaction.Shared, Guid? invocationId = null)
        where TResult : class, IRemoteResultEnvelope<TResult>
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (!Enum.IsDefined(transaction)) throw new ArgumentOutOfRangeException(nameof(transaction));
        cancellationToken.ThrowIfCancellationRequested();
        if (transaction == ApiTransaction.Shared && operation.GetActiveUnitOfWorkServices() is { } activeServices)
        {
            // Nested failures must unwind the existing pipeline before any boundary maps them to results.
            return (TResult)(await binding.ExecuteAsync(activeServices, arguments, cancellationToken, invocationId))!;
        }

        var parent = operation.Services;
        var presentationBoundary = parent is null || transaction == ApiTransaction.Independent;
        var principal = await (parent?.GetRequiredService<ICallerPrincipalResolver>() ?? caller)
            .GetPrincipalAsync(cancellationToken);
        using var identity = principalContext.Use(principal);
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        using var suspended = transaction == ApiTransaction.Independent ? operation.Suspend() : null;
        using var operationLease = operation.Enter(services);
        TResult result;
        try
        {
            foreach (var contributor in contributors)
                await contributor.InitializeAsync(services, cancellationToken);
            result = (TResult)(await binding.ExecuteAsync(services, arguments, cancellationToken, invocationId))!;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (presentationBoundary)
        {
            var failure = await services.GetRequiredService<IExceptionHandlerService>()
                .HandleAsync(null, exception, cancellationToken);
            result = TResult.CreateRemoteFailure(failure.Status, failure.Message ?? string.Empty);
            result.Metadata = failure.Metadata;
        }

        if (!presentationBoundary) return result;
        var json = services.GetRequiredService<IJsonSerializerOptionsProvider>().SerializerOptions;
        var traceId = result.Metadata is IDictionary<string, object?> metadata &&
            metadata.TryGetValue(ResultMetadataKeys.TraceId, out var captured) && captured is string existing
            ? existing
            : ResultTraceId.Capture();
        result.SetMetadata(ResultMetadataKeys.TraceId, traceId);
        return result.PrepareForPresentation(json, services.GetRequiredService<IResultErrorMessageProvider>(), traceId);
    }
}
