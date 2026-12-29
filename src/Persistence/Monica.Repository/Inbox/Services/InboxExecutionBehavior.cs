using System.Reflection;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore;
using Monica.Core.Execution;
using Monica.EventBus;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.Repository.Inbox.Annotations;
using Monica.Repository.Inbox.Models;
using Monica.Repository.UnitOfWork.Services;

namespace Monica.Repository.Inbox.Services;

/// <summary>Stages a consumer receipt and its handler effects inside the same operation transaction.</summary>
internal sealed class InboxExecutionBehavior<TInput, TResult>(
    UnitOfWorkManager unitOfWork,
    IEventDeliveryContext delivery,
    TimeProvider time) : IExecutionBehavior<TInput, TResult>
{
    /// <inheritdoc />
    public async Task<TResult> ExecuteAsync(ExecutionContext<TInput> context, ExecutionDelegate<TResult> next)
    {
        var descriptor = context.Descriptor;
        if (descriptor.Point != EventBusExecutionPoints.Handler
            && descriptor.Point != EventBusExecutionPoints.BatchHandler)
            return await next();

        var attribute = descriptor.EntryMethod?.GetCustomAttribute<InboxAttribute>(inherit: true)
            ?? descriptor.ComponentType.GetCustomAttribute<InboxAttribute>(inherit: true);
        if (attribute is null) return await next();
        if (descriptor.TransactionMode != ExecutionTransactionMode.Automatic)
            throw new InvalidOperationException($"Inbox handler '{descriptor.ComponentType}' must use an automatic transaction.");

        var consumer = context.Features.TryGet<EventHandlerExecutionFeature>(out var handler)
            && handler.ReceiverInstanceId is { } instanceId
            ? $"{attribute.Consumer}.instance.{instanceId:N}"
            : attribute.Consumer;
        if (typeof(TResult) != typeof(ExecutionUnit))
            throw new InvalidOperationException("Inbox deduplication requires a no-result EventBus handler boundary.");
        var batch = descriptor.Point == EventBusExecutionPoints.BatchHandler
            ? context.Features.GetRequired<EventBatchExecutionFeature>() : null;
        var metadata = context.Features.TryGet<EventDeliveryExecutionFeature>(out var forwarded)
            ? forwarded.Metadata : delivery.Current;
        var inputs = batch?.Metadata ?? (metadata is not null ? [metadata] : Array.Empty<EventDeliveryMetadata>());
        if (inputs.Count == 0 || inputs.Any(x => string.IsNullOrWhiteSpace(x.Source) || string.IsNullOrWhiteSpace(x.MessageId)))
            throw new InvalidOperationException($"Inbox handler '{descriptor.ComponentType}' requires stable incoming source and message identity.");

        var db = unitOfWork.RequireInboxOwner();
        var identities = inputs.Select(x => (Source: x.Source!, MessageId: x.MessageId!)).Distinct()
            .OrderBy(x => x.Source, StringComparer.Ordinal).ThenBy(x => x.MessageId, StringComparer.Ordinal).ToArray();
        var now = time.GetUtcNow().UtcDateTime;
        var provider = db.Database.ProviderName!;
        var claimed = provider.Contains("Npgsql", StringComparison.Ordinal) || provider.Contains("Gauss", StringComparison.Ordinal)
            ? await ClaimAsync(db, consumer, identities, now, context.CancellationToken)
            : await StageAsync(db, consumer, identities, now, context.CancellationToken);
        if (claimed.Count == 0) return (TResult)(object)ExecutionUnit.Value;

        if (batch is not null)
        {
            // Database lock order is stable across competing batches. The handler sees the original input order.
            var selected = new List<int>(claimed.Count);
            for (var i = 0; i < inputs.Count; i++)
                if (claimed.Remove((inputs[i].Source!, inputs[i].MessageId!))) selected.Add(i);
            batch.Retain(selected);
        }
        return await next();
    }

    private static async Task<HashSet<(string, string)>> ClaimAsync(DbContext db, string consumer,
        (string Source, string MessageId)[] identities, DateTime now, CancellationToken cancellationToken)
    {
        var entity = db.Model.FindEntityType(typeof(InboxReceipt))!;
        var sql = db.GetService<ISqlGenerationHelper>();
        var table = sql.DelimitIdentifier(entity.GetTableName()!, entity.GetSchema());
        string Column(string name) => sql.DelimitIdentifier(entity.FindProperty(name)!.GetColumnName());
        var owner = Column(nameof(InboxReceipt.Consumer));
        var source = Column(nameof(InboxReceipt.Source));
        var id = Column(nameof(InboxReceipt.MessageId));
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        if (db.Database.GetCommandTimeout() is { } timeout) command.CommandTimeout = timeout;
        command.CommandText = $"""
            INSERT INTO {table} ({owner}, {source}, {id}, {Column(nameof(InboxReceipt.ReceivedAtUtc))})
            SELECT @consumer, unnest(@sources), unnest(@ids), @received
            ON CONFLICT ({owner}, {source}, {id}) DO NOTHING RETURNING {source}, {id}
            """;
        Add("consumer", consumer);
        Add("sources", identities.Select(x => x.Source).ToArray());
        Add("ids", identities.Select(x => x.MessageId).ToArray());
        Add("received", DateTime.SpecifyKind(now, DateTimeKind.Unspecified));
        var claimed = new HashSet<(string, string)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) claimed.Add((reader.GetString(0), reader.GetString(1)));
        return claimed;

        void Add(string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }

    // Other relational providers arbitrate concurrent attempts at commit via the receipt primary key.
    private static async Task<HashSet<(string, string)>> StageAsync(DbContext db, string consumer,
        (string Source, string MessageId)[] identities, DateTime now, CancellationToken cancellationToken)
    {
        var receipts = db.Set<InboxReceipt>();
        var claimed = identities.ToHashSet();
        foreach (var group in identities.GroupBy(x => x.Source))
        foreach (var ids in group.Select(x => x.MessageId).Chunk(100))
        {
            var source = group.Key;
            var known = await receipts.AsNoTracking().Where(x => x.Consumer == consumer && x.Source == source
                && ids.Contains(x.MessageId)).Select(x => x.MessageId).ToListAsync(cancellationToken);
            foreach (var id in known) claimed.Remove((source, id));
        }
        receipts.AddRange(claimed.Select(x => new InboxReceipt
        {
            Source = x.Source, MessageId = x.MessageId, Consumer = consumer, ReceivedAtUtc = now
        }));
        return claimed;
    }
}
