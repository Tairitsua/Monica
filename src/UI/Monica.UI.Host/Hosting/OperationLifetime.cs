namespace Monica.UI.Hosting;

/// <summary>
/// Owns admitted asynchronous UI operations and drains them before retiring caller-owned resources.
/// </summary>
/// <remarks>
/// Admission reserves a tracked slot before invoking a producer. Retirement rejects new admissions, cancels
/// <see cref="Token"/>, drains every admitted operation, executes the first caller's cleanup once, and disposes
/// the underlying cancellation source. Producers, cancellation callbacks, and cleanup always execute outside the
/// admission lock. Do not await retirement from an operation admitted by the same lifetime.
/// </remarks>
public sealed class OperationLifetime : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _cancellation = new();
    private readonly HashSet<Task> _operations = [];
    private TaskCompletionSource? _retirement;
    private bool _retired;

    /// <summary>
    /// Initializes a new active operation lifetime.
    /// </summary>
    public OperationLifetime() => Token = _cancellation.Token;

    /// <summary>
    /// Gets the cancellation token signaled when retirement begins.
    /// </summary>
    public CancellationToken Token { get; }

    /// <summary>
    /// Gets whether retirement has begun.
    /// </summary>
    public bool IsRetired
    {
        get
        {
            lock (_gate) return _retired;
        }
    }

    /// <summary>
    /// Admits an asynchronous operation before invoking <paramref name="producer"/>; returns a canceled task when retired.
    /// </summary>
    /// <param name="producer">The operation to execute with the effective cancellation token.</param>
    /// <param name="cancellationToken">
    /// Optional caller-owned cancellation token linked with <see cref="Token"/> for this invocation only.
    /// An <see cref="OperationCanceledException"/> from any other token faults the returned task with that
    /// exception so callers still observe cancellation while retirement reports it as a failure.
    /// </param>
    public Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> producer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(producer);
        TaskCompletionSource<T> completion;
        lock (_gate)
        {
            if (_retired) return Task.FromCanceled<T>(new CancellationToken(canceled: true));
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _operations.Add(completion.Task);
        }

        _ = CompleteAsync(producer, cancellationToken, completion);
        return completion.Task;
    }

    /// <summary>
    /// Admits an asynchronous operation before invoking <paramref name="producer"/>; returns a canceled task when retired.
    /// </summary>
    /// <param name="producer">The operation to execute with the effective cancellation token.</param>
    /// <param name="cancellationToken">
    /// Optional caller-owned cancellation token linked with <see cref="Token"/> for this invocation only.
    /// </param>
    public Task RunAsync(
        Func<CancellationToken, Task> producer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(producer);
        return RunAsync(async token =>
        {
            await producer(token);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Attempts to admit an asynchronous operation while the lifetime is active.
    /// </summary>
    /// <param name="producer">The operation to execute when admitted.</param>
    /// <param name="operation">
    /// Receives the tracked operation task when admitted, or <see cref="Task.CompletedTask"/> when already retired.
    /// </param>
    /// <param name="cancellationToken">
    /// Optional caller-owned cancellation token linked with <see cref="Token"/> for this invocation only.
    /// </param>
    /// <returns><see langword="true"/> if admitted; <see langword="false"/> if the lifetime is already retired.</returns>
    public bool TryRunAsync(
        Func<CancellationToken, Task> producer,
        out Task operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(producer);
        TaskCompletionSource<bool> completion;
        lock (_gate)
        {
            if (_retired)
            {
                operation = Task.CompletedTask;
                return false;
            }

            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _operations.Add(completion.Task);
        }

        _ = CompleteAsync(async token =>
        {
            await producer(token);
            return true;
        }, cancellationToken, completion);
        operation = completion.Task;
        return true;
    }

    /// <summary>
    /// Executes a synchronous owner-state mutation while preventing retirement from intervening.
    /// </summary>
    /// <remarks>
    /// Keep <paramref name="update"/> strictly synchronous and local; do not invoke external producers,
    /// subscriber callbacks, cancellation, or cleanup inside it.
    /// </remarks>
    /// <returns><see langword="true"/> if applied before retirement; otherwise <see langword="false"/>.</returns>
    public bool TryApply(Action update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_gate)
        {
            if (_retired) return false;
            update();
            return true;
        }
    }

    /// <summary>
    /// Retires the lifetime without additional cleanup; repeated calls share the same completion.
    /// </summary>
    public ValueTask RetireAsync() => RetireAsync(static () => ValueTask.CompletedTask);

    /// <summary>
    /// Retires the lifetime and runs synchronous <paramref name="cleanup"/> once after all admitted operations drain.
    /// </summary>
    public ValueTask RetireAsync(Action cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        return RetireAsync(() =>
        {
            cleanup();
            return ValueTask.CompletedTask;
        });
    }

    /// <summary>
    /// Retires the lifetime and awaits <paramref name="cleanup"/> once after all admitted operations drain.
    /// </summary>
    public ValueTask RetireAsync(Func<ValueTask> cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        TaskCompletionSource completion;
        Task[] operations;
        lock (_gate)
        {
            if (_retirement is not null) return new(_retirement.Task);
            _retired = true;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _retirement = completion;
            operations = [.. _operations];
        }

        _ = CompleteRetirementAsync(operations, cleanup, completion);
        return new(completion.Task);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => RetireAsync();

    private async Task CompleteAsync<T>(
        Func<CancellationToken, Task<T>> producer,
        CancellationToken callerToken,
        TaskCompletionSource<T> completion)
    {
        CancellationTokenSource? linked = null;
        var effectiveToken = Token;
        try
        {
            if (callerToken.CanBeCanceled)
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(Token, callerToken);
                effectiveToken = linked.Token;
            }

            effectiveToken.ThrowIfCancellationRequested();
            completion.TrySetResult(await producer(effectiveToken));
        }
        catch (OperationCanceledException exception)
            when (IsOwnerCancellation(exception, linked))
        {
            completion.TrySetCanceled(Token);
        }
        catch (OperationCanceledException exception)
            when (IsCallerCancellation(exception, callerToken, linked))
        {
            completion.TrySetCanceled(callerToken);
        }
        catch (OperationCanceledException exception)
        {
            // Preserve the original cancellation exception for live callers while keeping the task faulted
            // so retirement never treats an unexpected foreign cancellation as owner retirement.
            completion.TrySetException(exception);
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
        finally
        {
            linked?.Dispose();
            lock (_gate) _operations.Remove(completion.Task);
        }
    }

    private bool IsOwnerCancellation(OperationCanceledException exception, CancellationTokenSource? linked)
    {
        if (!Token.IsCancellationRequested && !IsRetired) return false;
        return exception.CancellationToken == Token
            || (linked is not null && exception.CancellationToken == linked.Token);
    }

    private static bool IsCallerCancellation(
        OperationCanceledException exception,
        CancellationToken callerToken,
        CancellationTokenSource? linked)
    {
        if (!callerToken.IsCancellationRequested) return false;
        return exception.CancellationToken == callerToken
            || (linked is not null && exception.CancellationToken == linked.Token);
    }

    private async Task CompleteRetirementAsync(
        Task[] operations,
        Func<ValueTask> cleanup,
        TaskCompletionSource completion)
    {
        var failures = new List<Exception>();
        try { await _cancellation.CancelAsync(); }
        catch (Exception exception) { failures.Add(exception); }

        foreach (var operation in operations)
        {
            try { await operation; }
            catch (OperationCanceledException) when (operation.IsCanceled) { }
            catch (Exception exception) { failures.Add(exception); }
        }

        try { await cleanup(); }
        catch (Exception exception) { failures.Add(exception); }

        try { _cancellation.Dispose(); }
        catch (Exception exception) { failures.Add(exception); }

        if (failures.Count == 0) completion.TrySetResult();
        else completion.TrySetException(new AggregateException("Operation lifetime retirement failed.", failures));
    }
}
