using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Monica.EventBus.Models;
using Monica.Repository.Outbox.Models;

namespace Monica.Repository.Outbox.Services;

internal sealed partial class OutboxStorage<TDbContext>
{
    private const int MAX_ACKNOWLEDGMENT_BATCH_SIZE = 100;

    private async Task<int> SettleAsync(TDbContext db, IReadOnlyList<OutboxMessage> candidates,
        IReadOnlyList<EventSendResult> results, CancellationToken deadline, CancellationToken cancellationToken)
    {
        var acknowledged = 0;
        // A delivery group is a slice of one claim and therefore shares its non-null lease token.
        var accepted = candidates.Where((_, index) => results[index].Status == EventSendStatus.Accepted);
        foreach (var batch in accepted.Chunk(MAX_ACKNOWLEDGMENT_BATCH_SIZE))
            acknowledged += await AcknowledgeAsync(db, batch, deadline, cancellationToken);

        var failures = candidates.Select((row, index) => (Row: row, Result: results[index]))
            .Where(item => item.Result.Status != EventSendStatus.Accepted);
        foreach (var batch in failures.Chunk(MAX_ACKNOWLEDGMENT_BATCH_SIZE))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested)
                progress.Unconfirmed(batch.Length, "deadline");
            else
            {
                var failed = batch.Count(item => item.Result.Status == EventSendStatus.Failed);
                if (failed > 0) progress.Unconfirmed(failed, "failed");
                if (failed < batch.Length) progress.Unconfirmed(batch.Length - failed, "unknown");
            }
            if (UsesNativeClaims(db))
                await SettleNativeFailuresAsync(db, batch, deadline, cancellationToken);
            else
                foreach (var (row, result) in batch)
                    await SettleFailureAsync(db, row, result, deadline, cancellationToken);
        }
        return acknowledged;
    }

    private async Task<int> AcknowledgeAsync(TDbContext db, OutboxMessage[] candidates,
        CancellationToken deadline, CancellationToken cancellationToken)
    {
        var sequences = candidates.Select(candidate => candidate.Sequence).ToArray();
        var lease = candidates[0].LeaseId;
        var owned = db.Set<OutboxMessage>().Where(row => sequences.Contains(row.Sequence)
            && row.LeaseId == lease && row.DeliveredAtUtc == null);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            deadline.ThrowIfCancellationRequested();
            var acknowledgedAt = time.GetUtcNow().UtcDateTime;
            var count = await owned.ExecuteUpdateAsync(update => update.SetProperty(row => row.DeliveredAtUtc, acknowledgedAt)
                .SetProperty(row => row.LeaseId, (Guid?)null)
                .SetProperty(row => row.LeaseUntilUtc, (DateTime?)null)
                .SetProperty(row => row.LastError, (string?)null), deadline);
            progress.Acknowledged(count);
            if (count < candidates.Length) progress.Unconfirmed(candidates.Length - count, "ack");
            return count;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // The broker accepted these messages; a failed/ambiguous database acknowledgment is not a send failure.
            // Do not release claims or retry individual updates: the statement may already have committed.
            progress.Unconfirmed(candidates.Length, deadline.IsCancellationRequested ? "deadline" : "ack");
            await RecordUnconfirmedAsync(owned, candidates[0].MessageId, exception);
            return 0;
        }
    }

    private double RetryDelay(OutboxMessage row)
    {
        var ceiling = Options.RetryMaxDelay.TotalMilliseconds;
        var delay = Math.Min(ceiling, Options.RetryBaseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(row.Attempts - 1, 16)));
        return Math.Min(ceiling, delay * (0.8 + Random.Shared.NextDouble() * 0.4));
    }

    private static string Describe(Exception exception)
    {
        var error = exception.ToString();
        return error.Length > 1000 ? error[..1000] : error;
    }

    private async Task SettleNativeFailuresAsync(TDbContext db, (OutboxMessage Row, EventSendResult Result)[] batch,
        CancellationToken deadline, CancellationToken cancellationToken)
    {
        var first = batch[0];
        logger.LogWarning(first.Result.Error, "Outbox delivery not confirmed for {Count} messages starting with {Id}.",
            batch.Length, first.Row.MessageId);
        // A negative delay records diagnostics without releasing an ambiguous send for immediate replay.
        var delays = batch.Select(x => x.Result.Status == EventSendStatus.Failed &&
            x.Result.Error is not OperationCanceledException && !deadline.IsCancellationRequested
                ? RetryDelay(x.Row) : -1d).ToArray();
        var mapping = new MessageTableSql<OutboxMessage>(db);
        var lease = mapping.Column(nameof(OutboxMessage.LeaseId));
        var until = mapping.Column(nameof(OutboxMessage.LeaseUntilUtc));
        var retry = mapping.Column(nameof(OutboxMessage.NextAttemptAtUtc));
        var sql = $$"""
            UPDATE {{mapping.Table}} AS msg SET
              {{mapping.Column(nameof(OutboxMessage.LastError))}} = input.error_text,
              {{lease}} = CASE WHEN input.delay_ms < 0 THEN msg.{{lease}} END,
              {{until}} = CASE WHEN input.delay_ms < 0 THEN msg.{{until}} END,
              {{retry}} = CASE WHEN input.delay_ms < 0 THEN msg.{{retry}} ELSE
                (clock_timestamp() AT TIME ZONE 'UTC') + input.delay_ms * INTERVAL '1 millisecond' END
            FROM (SELECT unnest({0}) AS seq, unnest({1}) AS delay_ms, unnest({2}) AS error_text) AS input
            WHERE msg.{{mapping.Column(nameof(OutboxMessage.Sequence))}} = input.seq
              AND msg.{{lease}} = {3} AND msg.{{mapping.Column(nameof(OutboxMessage.DeliveredAtUtc))}} IS NULL
            """;
        try
        {
            object[] args = [batch.Select(x => x.Row.Sequence).ToArray(), delays,
                batch.Select(x => Describe(x.Result.Error!)).ToArray(), first.Row.LeaseId!.Value];
            await db.Database.ExecuteSqlRawAsync(sql, args, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            logger.LogError(error, "Outbox settlement failed for {Count} messages. Claims will expire.", batch.Length);
        }
    }

    private async Task SettleFailureAsync(TDbContext db, OutboxMessage candidate, EventSendResult result,
        CancellationToken deadline, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var exception = result.Error!;
        var owned = db.Set<OutboxMessage>().Where(row => row.Sequence == candidate.Sequence
            && row.LeaseId == candidate.LeaseId && row.DeliveredAtUtc == null);
        if (result.Status == EventSendStatus.Unknown || deadline.IsCancellationRequested || exception is OperationCanceledException)
        {
            await RecordUnconfirmedAsync(owned, candidate.MessageId, exception);
            return;
        }

        logger.LogError(exception, "Outbox delivery failed for message {MessageId}; it remains due for retry.", candidate.MessageId);
        var error = Describe(exception);
        try
        {
            var retryAt = time.GetUtcNow().UtcDateTime.AddMilliseconds(RetryDelay(candidate));
            await owned.ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseId, (Guid?)null)
                .SetProperty(row => row.LeaseUntilUtc, (DateTime?)null)
                .SetProperty(row => row.NextAttemptAtUtc, retryAt)
                .SetProperty(row => row.LastError, error), CancellationToken.None);
        }
        catch (Exception cleanup)
        {
            logger.LogError(cleanup, "Failed to update outbox claim for message {MessageId}; lease expiry will permit retry.", candidate.MessageId);
        }
    }

    private async Task RecordUnconfirmedAsync(IQueryable<OutboxMessage> owned, string messageId, Exception exception)
    {
        logger.LogWarning(exception, "Outbox delivery or acknowledgment is unconfirmed, starting with message {MessageId}; unacknowledged claims remain until lease expiry.", messageId);
        var error = Describe(exception);
        try
        {
            // Never clear a lease or overwrite a row that has already been acknowledged or reclaimed.
            await owned.ExecuteUpdateAsync(update => update.SetProperty(row => row.LastError, error), CancellationToken.None);
        }
        catch (Exception cleanup)
        {
            logger.LogError(cleanup, "Failed to record the unconfirmed outbox delivery for message {MessageId}; lease expiry will permit retry.", messageId);
        }
    }
}
