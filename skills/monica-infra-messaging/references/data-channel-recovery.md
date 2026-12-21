# Recover outbound writes

Use this pattern only when a caller must decide whether replay is safe. For ordinary sends, [register a channel and write once](data-channels.md#register-setups-and-send-messages).

For durable work, call `WriteWithOutcomeAsync` once in place of `WriteAsync`. Inspect the target state separately from `Error`, which can include late cancellation or scope disposal.

| State | What the caller can infer |
| --- | --- |
| `NotStarted` | No target write began. Correct invalid input or back off before retrying a temporary fault. |
| `Indeterminate` | A target may have accepted some or all data. Reconcile before replay unless the protocol tolerates duplicates. |
| `Completed` | All selected sends completed. A later pipeline error does not undo them. |

TCP and UDP report local writes, serial includes flush, OpenWire awaits producer send, and Kafka requires `Persisted`. None proves remote processing. A partially successful TCP broadcast is indeterminate. Inspect `LastBroadcastFailure` for the affected connections.

For example, claim one durable queue head per ordered stream, commit that claim, then send outside the database transaction. The following application code uses a store whose updates check the attempt identity.

```csharp
var result = await writer.WriteWithOutcomeAsync(item.Payload, stoppingToken);
using var settle = new CancellationTokenSource(TimeSpan.FromSeconds(10));
await (result.State switch
{
    ChannelWriteState.Completed => store.MarkWrittenAsync(item.AttemptId, settle.Token),
    ChannelWriteState.NotStarted => store.DeferAsync(item.AttemptId, result.Error, settle.Token),
    _ => store.HoldForReviewAsync(item.AttemptId, result.Error, settle.Token)
});
stoppingToken.ThrowIfCancellationRequested();
```

Retry failed settlement separately. Reconcile an expired claim because the process could have stopped after sending. Keep other streams moving with bounded concurrency and preserve the original message identity on replay.

Custom writers need only `WriteAsync`. The extension conservatively reports a failed call as indeterminate unless the writer implements `IChannelWriterWithOutcome<T>`. Custom transports implementing `IChannelOutput` call `data.BeginWrite()` just before each target write and `data.CompleteWrite()` after the last success.
