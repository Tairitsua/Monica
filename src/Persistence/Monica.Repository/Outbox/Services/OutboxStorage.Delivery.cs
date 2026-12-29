using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.EventBus.Services.Support;
using Monica.Repository.Outbox.Models;

namespace Monica.Repository.Outbox.Services;

internal sealed partial class OutboxStorage<TDbContext>
{
    private readonly SemaphoreSlim _deliverySlots = new(options.DeliveryConcurrency, options.DeliveryConcurrency);

    // A scheduling hint shared by passes on this store. Leases and ordering remain database-owned.
    private sealed record Sweep(long After, long End);
    private Sweep? _sweep;

    public async Task<OutboxPass> DrainAsync(int maximumMessages, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumMessages, 1);
        if (System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("Outbox delivery cannot run inside an ambient transaction; claims must commit before sending.");
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        var eligibleKeys = scope.ServiceProvider.GetRequiredService<OutboxRoutes>().GetKeys(Options.IsShared);
        if (eligibleKeys.Length == 0) return default;

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var active = new List<Task<int>>();
        var remaining = maximumMessages;
        var sweep = Volatile.Read(ref _sweep);
        var cursor = sweep?.After ?? long.MinValue;
        var wrapped = false;
        var sawOrdered = false;
        var delivered = 0;
        var attempts = 0;
        try
        {
            while (remaining > 0 || active.Count > 0)
            {
                stopping.Token.ThrowIfCancellationRequested();
                var available = ReserveDeliverySlots(remaining);
                if (available > 0)
                {
                    var reserved = available;
                    try
                    {
                        // Include the claim round trip in the send budget. Reserve capacity before touching the rows.
                        var started = time.GetTimestamp();
                        var claimed = await ClaimAsync(db, cursor, available, eligibleKeys, stopping.Token);
                        // A completed predecessor can unlock a lower storage key. Revisit it at the tail,
                        // without restarting at the same failed heads after every ordered claim.
                        if (claimed.Count == 0 && cursor != long.MinValue && (sawOrdered || sweep is not null && !wrapped))
                        {
                            wrapped = true;
                            cursor = long.MinValue;
                            claimed = await ClaimAsync(db, cursor, available, eligibleKeys, stopping.Token);
                        }
                        if (claimed.Count != 0)
                        {
                            attempts += claimed.Count;
                            progress.Claimed(claimed.Count);
                            remaining -= claimed.Count;
                            sawOrdered |= claimed.Any(row => row.OutboxPosition.HasValue);
                            cursor = claimed[^1].Sequence;
                            foreach (var batch in CreateDeliveryBatches(claimed, scope.ServiceProvider))
                            {
                                reserved -= batch.Rows.Count;
                                active.Add(DeliverAsync(batch, started, stopping.Token));
                            }
                        }
                        // Only an ordered predecessor can make another existing row eligible on acknowledgment.
                        if (!sawOrdered && claimed.Count < available) remaining = 0;
                    }
                    finally { if (reserved > 0) _deliverySlots.Release(reserved); }
                }
                if (active.Count == 0) break;
                await Task.WhenAny(active);
                foreach (var completed in active.Where(task => task.IsCompleted).ToArray())
                {
                    delivered += await completed;
                    active.Remove(completed);
                }
            }
            if (attempts == maximumMessages && !wrapped && (sweep is not null || delivered < attempts))
            {
                // Freeze the tail once, only after a saturated pass with unconfirmed rows. Even if
                // writers never stop, crossing this sequence returns the next pass to earlier retries.
                var end = sweep?.End ?? await db.Set<OutboxMessage>().Where(row => row.DeliveredAtUtc == null)
                    .OrderByDescending(row => row.Sequence).Select(row => row.Sequence).FirstOrDefaultAsync(stopping.Token);
                Interlocked.CompareExchange(ref _sweep, cursor < end ? new Sweep(cursor, end) : null, sweep);
            }
            else if (sweep is not null && (attempts > 0 || wrapped))
            {
                Interlocked.CompareExchange(ref _sweep, null, sweep);
            }
            progress.PassCompleted(attempts, delivered);
            return new(attempts, delivered);
        }
        catch
        {
            if (!cancellationToken.IsCancellationRequested)
                progress.PassCompleted(attempts, delivered, scanFailed: true);
            // A failed scan or caller cancellation must not leave other delivery scopes running unobserved.
            await stopping.CancelAsync();
            try { await Task.WhenAll(active); }
            catch (Exception) { } // Preserve the original failure; each delivery records its own send failure.
            throw;
        }
    }

    private int ReserveDeliverySlots(int maximum)
    {
        var reserved = 0;
        while (reserved < maximum && _deliverySlots.Wait(0)) reserved++;
        return reserved;
    }

    private readonly record struct DeliveryBatch(ArraySegment<OutboxMessage> Rows, ArraySegment<EventMessage> Messages);

    private static IEnumerable<DeliveryBatch> CreateDeliveryBatches(List<OutboxMessage> candidates, IServiceProvider services)
    {
        if (candidates.Count == 1)
        {
            var row = candidates[0];
            yield return new DeliveryBatch(new[] { row }, new[] { row.ToEventMessage() });
            yield break;
        }

        foreach (var route in candidates.GroupBy(row => (row.ServiceKey, row.TopicName)))
        {
            var rows = route.ToArray();
            var messages = Array.ConvertAll(rows, row => row.ToEventMessage());
            EventBatchLimits? limits = null;
            if (rows.Length > 1)
            {
                var transport = route.Key.ServiceKey is { Length: > 0 } key
                    ? services.GetKeyedService<IEventTransport>(key) : services.GetService<IEventTransport>();
                limits = (transport as IEventBatchTransport)?.BatchLimits;
            }

            var offset = 0;
            foreach (var count in limits?.GetBatchSizes(messages) ?? Enumerable.Repeat(1, rows.Length))
            {
                yield return new DeliveryBatch(new ArraySegment<OutboxMessage>(rows, offset, count),
                    new ArraySegment<EventMessage>(messages, offset, count));
                offset += count;
            }
        }
    }

    private async Task<int> DeliverAsync(DeliveryBatch batch, long claimStarted, CancellationToken cancellationToken)
    {
        progress.Active(batch.Rows.Count);
        CancellationTokenSource? timeout = null;
        CancellationTokenSource? deadline = null;
        Task<int>? delivery = null;
        try
        {
            var duration = Options.DeliveryLease;
            var margin = TimeSpan.FromTicks(Math.Min(TimeSpan.TicksPerSecond, duration.Ticks / 10));
            var remaining = duration - margin - time.GetElapsedTime(claimStarted);
            if (remaining <= TimeSpan.Zero)
            {
                progress.Unconfirmed(batch.Rows.Count, "deadline");
                return 0;
            }
            cancellationToken.ThrowIfCancellationRequested();
            timeout = new CancellationTokenSource(remaining, time);
            deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            var token = deadline.Token;
            delivery = SendAndSettleAsync(batch, token, cancellationToken);
            try { return await delivery.WaitAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                logger.LogWarning("Outbox delivery deadline elapsed for {Count} message(s), starting with {MessageId}; capacity remains occupied until sending finishes.", batch.Rows.Count, batch.Rows[0].MessageId);
                return 0;
            }
        }
        finally
        {
            // Waiting can end before sending. The real operation retains its scope, cancellation sources and slot.
            _ = ReleaseDeliverySlotAsync(delivery ?? Task.FromResult(0), timeout, deadline, batch.Rows);
        }
    }

    private async Task ReleaseDeliverySlotAsync(Task<int> delivery, CancellationTokenSource? timeout,
        CancellationTokenSource? deadline, IReadOnlyList<OutboxMessage> candidates)
    {
        try { await delivery; }
        catch (OperationCanceledException) { }
        catch (Exception exception) { logger.LogError(exception, "Outbox delivery operation failed, starting with message {MessageId}.", candidates[0].MessageId); }
        finally
        {
            deadline?.Dispose();
            timeout?.Dispose();
            progress.Active(-candidates.Count);
            _deliverySlots.Release(candidates.Count);
        }
    }

    private async Task<int> SendAndSettleAsync(DeliveryBatch batch, CancellationToken deadline,
        CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<TDbContext>();
        IReadOnlyList<EventSendResult> results;
        try
        {
            deadline.ThrowIfCancellationRequested();
            var message = batch.Messages[0];
            var transport = message.Metadata.ServiceKey is { } key
                ? services.GetRequiredKeyedService<IEventTransport>(key)
                : services.GetRequiredService<IEventTransport>();
            if (batch.Messages.Count == 1)
                results = [await transport.SendAsync(message, deadline)];
            else
            {
                results = await ((IEventBatchTransport)transport).SendBatchAsync(batch.Messages, deadline);
                EventTransportBatch.ValidateResults(results, batch.Messages.Count);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // A thrown batch call has no trustworthy per-entry outcome. Keep those claims until expiry.
            var result = batch.Rows.Count > 1 || exception is OperationCanceledException
                ? EventSendResult.Unknown(exception) : EventSendResult.Failed(exception);
            results = Enumerable.Repeat(result, batch.Rows.Count).ToArray();
        }

        return await SettleAsync(db, batch.Rows, results, deadline, cancellationToken);
    }
}
